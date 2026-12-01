using System.Data.Common;
using Flowly.Jobs;
using Flowly.Jobs.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Flowly;

/// <summary>
///     Extension methods for registering SQLite-backed job state tracking via <see cref="IFlowlyBuilder"/>.
/// </summary>
public static class SQLiteJobStateTrackerRegistrationExtension
{
    /// <summary>
    ///     Adds job state tracking backed by SQLite.
    /// </summary>
    /// <remarks>
    ///     Registers the EF Core job state repositories using SQLite. By default a hosted service runs pending EF Core
    ///     migrations at startup; set <paramref name="enableMigrations"/> to <see langword="false"/> when
    ///     migrations are managed externally (e.g. via a deployment pipeline).
    /// </remarks>
    /// <param name="flowlyBuilder">The <see cref="IFlowlyBuilder"/> to configure.</param>
    /// <param name="connection">
    ///     The name of a connection string in <c>IConfiguration</c> (looked up under <c>ConnectionStrings:</c>),
    ///     or a literal SQLite connection string if no matching entry is found, for example <c>Data Source=flowly-jobs.db</c>.
    ///     When the value is neither the name of a configured connection string nor a valid SQLite connection string,
    ///     registration still completes and the first database access throws an
    ///     <see cref="InvalidOperationException"/> naming the missing connection string.
    /// </param>
    /// <param name="enableMigrations">
    ///     When <see langword="true"/> (the default), a hosted service applies pending EF Core migrations
    ///     automatically at application startup. Set to <see langword="false"/> to manage migrations externally.
    /// </param>
    /// <param name="configure">
    ///     An optional delegate to configure <see cref="JobStateTrackingOptions"/>, such as automatic
    ///     deletion intervals for completed and failed jobs.
    /// </param>
    /// <returns>The same <see cref="IFlowlyBuilder"/> instance, for fluent chaining.</returns>
    public static IFlowlyBuilder AddSQLiteJobStateTracking(
        this IFlowlyBuilder flowlyBuilder,
        string connection,
        bool enableMigrations = true,
        Action<JobStateTrackingOptions>? configure = null)
    {
        if (configure is not null)
            flowlyBuilder.Services.Configure(configure);

        var connectionString = ResolveConnectionString(flowlyBuilder.Configuration, connection);

        if (connectionString is not null)
            RegisterInMemoryKeepAliveIfNeeded(flowlyBuilder.Services, connectionString);

        flowlyBuilder
            .AddJobStateTracking()
            .AddRepositories(dbOptions =>
            {
                dbOptions.UseSqlite(
                    connectionString,
                    sqliteOptions =>
                        sqliteOptions.MigrationsAssembly(
                            typeof(SQLiteJobStateTrackerRegistrationExtension).Assembly.GetName().Name));

                if (connectionString is null)
                    dbOptions.AddInterceptors(new UnconfiguredConnectionStringInterceptor(connection));
            });

        if (enableMigrations) flowlyBuilder.Services.AddJobHandlerStateDatabaseMigrations();

        return flowlyBuilder;
    }

    /// <summary>
    ///     Adds a read-only job state tracking client backed by SQLite.
    /// </summary>
    /// <remarks>
    ///     Registers only the EF Core query repositories — no job processing infrastructure, no background
    ///     services, and no migration service. Use this in applications that need to query job state (e.g.
    ///     an API or dashboard) without participating in job processing.
    /// </remarks>
    /// <param name="flowlyBuilder">The <see cref="IFlowlyBuilder"/> to configure.</param>
    /// <param name="connection">
    ///     The name of a connection string in <c>IConfiguration</c> (looked up under <c>ConnectionStrings:</c>),
    ///     or a literal SQLite connection string if no matching entry is found, for example <c>Data Source=flowly-jobs.db</c>.
    ///     When the value is neither the name of a configured connection string nor a valid SQLite connection string,
    ///     registration still completes and the first database access throws an
    ///     <see cref="InvalidOperationException"/> naming the missing connection string.
    /// </param>
    /// <returns>The same <see cref="IFlowlyBuilder"/> instance, for fluent chaining.</returns>
    public static IFlowlyBuilder AddJobStateTrackingClient(
        this IFlowlyBuilder flowlyBuilder,
        string connection)
    {
        var connectionString = ResolveConnectionString(flowlyBuilder.Configuration, connection);

        flowlyBuilder.AddRepositories(dbOptions =>
        {
            dbOptions.UseSqlite(connectionString);

            if (connectionString is null)
                dbOptions.AddInterceptors(new UnconfiguredConnectionStringInterceptor(connection));
        });

        return flowlyBuilder;
    }

    private static void RegisterInMemoryKeepAliveIfNeeded(IServiceCollection services, string connectionString)
    {
        var builder = new SqliteConnectionStringBuilder(connectionString);

        if (builder.DataSource == ":memory:")
            throw new InvalidOperationException(
                "The ':memory:' data source cannot be used with Flowly SQLite job state tracking because it " +
                "creates an isolated database per connection. Use a named shared in-memory database instead: " +
                "Data Source=<name>;Mode=Memory;Cache=Shared");

        if (builder.Mode != SqliteOpenMode.Memory)
            return;

        if (builder.Cache != SqliteCacheMode.Shared)
            throw new InvalidOperationException(
                "SQLite in-memory databases require Cache=Shared when used with Flowly job state tracking " +
                "because the infrastructure opens multiple connections. " +
                "Use: Data Source=<name>;Mode=Memory;Cache=Shared");

        var connection = new SqliteConnection(connectionString);
        connection.Open();
        services.AddSingleton(new InMemoryConnectionKeepAlive(connection));
    }

    private sealed class InMemoryConnectionKeepAlive(SqliteConnection connection) : IDisposable
    {
        public void Dispose() => connection.Dispose();
    }

    private static string? ResolveConnectionString(IConfiguration configuration, string connection)
    {
        var configuredConnectionString = configuration.GetConnectionString(connection);

        if (configuredConnectionString is not null)
            return configuredConnectionString;

        return IsSqliteConnectionString(connection) ? connection : null;
    }

    private static bool IsSqliteConnectionString(string value)
    {
        try
        {
            _ = new SqliteConnectionStringBuilder(value);
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private sealed class UnconfiguredConnectionStringInterceptor(string connection) : DbConnectionInterceptor
    {
        public override InterceptionResult<DbConnection> ConnectionCreating(ConnectionCreatingEventData eventData, InterceptionResult<DbConnection> result)
            => throw new InvalidOperationException(
                $"Connection string '{connection}' is not configured. Flowly SQLite job state tracking found no " +
                $"'ConnectionStrings:{connection}' entry in the configuration, and '{connection}' is not a SQLite connection " +
                "string itself. Add the entry to the configuration of the current environment, or pass a literal SQLite " +
                "connection string such as 'Data Source=flowly-jobs.db'.");
    }
}
