using Flowly.MessageStreams;
using Flowly.MessageStreams.DatabaseModel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Flowly.MessageStreams.SQLite.Tests;

public class SQLiteMessageStreamPersistenceRegistrationExtensionTests
{
    public class AddSQLiteMessageStreamPersistence
    {
        [Fact]
        public void WithConnectionStringName_ResolvesConnectionStringFromConfiguration()
        {
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:MsgStreamDb"] = "Data Source=cfg-message-streams.db"
                })
                .Build();
            var builder = new StubFlowlyBuilder(new ServiceCollection(), configuration);

            builder.AddSQLiteMessageStreamPersistence("MsgStreamDb", enableMigrations: false);

            Assert.Contains("cfg-message-streams.db", ResolveConnectionString(builder.Services, null));
        }

        [Fact]
        public void WithLiteralConnectionString_UsesValueDirectly()
        {
            var builder = new StubFlowlyBuilder(new ServiceCollection(), new ConfigurationBuilder().Build());

            builder.AddSQLiteMessageStreamPersistence("Data Source=direct-message-streams.db", enableMigrations: false);

            Assert.Contains("direct-message-streams.db", ResolveConnectionString(builder.Services, null));
        }

        [Fact]
        public void WithBareMemoryDataSource_Throws()
        {
            var builder = new StubFlowlyBuilder(new ServiceCollection(), new ConfigurationBuilder().Build());

            Assert.Throws<InvalidOperationException>(() =>
                builder.AddSQLiteMessageStreamPersistence("Data Source=:memory:", enableMigrations: false));
        }

        [Fact]
        public void WithMemoryModeButNoSharedCache_Throws()
        {
            var builder = new StubFlowlyBuilder(new ServiceCollection(), new ConfigurationBuilder().Build());

            Assert.Throws<InvalidOperationException>(() =>
                builder.AddSQLiteMessageStreamPersistence("Data Source=test;Mode=Memory", enableMigrations: false));
        }

        [Fact]
        public void WithSharedMemoryCache_Succeeds()
        {
            var builder = new StubFlowlyBuilder(new ServiceCollection(), new ConfigurationBuilder().Build());

            builder.AddSQLiteMessageStreamPersistence($"Data Source={Guid.NewGuid()};Mode=Memory;Cache=Shared", enableMigrations: false);

            Assert.NotNull(ResolveConnectionString(builder.Services, null));
        }

        [Fact]
        public void WithUnconfiguredConnectionName_CompletesRegistration()
        {
            var builder = new StubFlowlyBuilder(new ServiceCollection(), new ConfigurationBuilder().Build());

            var exception = Record.Exception(() => builder.AddSQLiteMessageStreamPersistence("MsgStreamDb", enableMigrations: false));

            Assert.Null(exception);
        }

        [Fact]
        public void WithUnconfiguredConnectionName_ThrowsNamingTheConnectionStringOnFirstDatabaseAccess()
        {
            var builder = new StubFlowlyBuilder(new ServiceCollection(), new ConfigurationBuilder().Build());
            builder.AddSQLiteMessageStreamPersistence("MsgStreamDb", enableMigrations: false);

            var exception = Assert.Throws<InvalidOperationException>(() => OpenConnection(builder.Services));

            Assert.Contains("Connection string 'MsgStreamDb' is not configured", exception.Message);
        }

        [Fact]
        public void WithUnconfiguredConnectionName_ThrowsNamingTheConnectionStringOnMigration()
        {
            var builder = new StubFlowlyBuilder(new ServiceCollection(), new ConfigurationBuilder().Build());
            builder.AddSQLiteMessageStreamPersistence("MsgStreamDb", enableMigrations: false);

            var exception = Assert.Throws<InvalidOperationException>(() => Migrate(builder.Services));

            Assert.Contains("Connection string 'MsgStreamDb' is not configured", exception.Message);
        }
    }

    private static void OpenConnection(IServiceCollection services)
    {
        using var context = CreateDbContext(services);
        context.Database.OpenConnection();
    }

    private static void Migrate(IServiceCollection services)
    {
        using var context = CreateDbContext(services);
        context.Database.Migrate();
    }

    private static MessageStreamCheckpointDataContext CreateDbContext(IServiceCollection services)
        => services
            .Where(s => s.ServiceType == typeof(MessageStreamCheckpointStoreRegistry))
            .Select(s => s.ImplementationInstance)
            .OfType<MessageStreamCheckpointStoreRegistry>()
            .First()
            .Resolve(null)
            .CreateDbContext();

    private static string? ResolveConnectionString(IServiceCollection services, string? name)
    {
        var registry = services
            .Where(s => s.ServiceType == typeof(MessageStreamCheckpointStoreRegistry))
            .Select(s => s.ImplementationInstance)
            .OfType<MessageStreamCheckpointStoreRegistry>()
            .First();

        using var context = registry.Resolve(name).CreateDbContext();
        return context.Database.GetConnectionString();
    }

    private sealed class StubFlowlyBuilder(IServiceCollection services, IConfiguration configuration) : IFlowlyBuilder
    {
        public IServiceCollection Services => services;
        public IConfiguration Configuration => configuration;
        public ITopologyNameResolver TopologyNameResolver => new Flowly.MessageInfrastructure.KebabCaseTopologyNameResolver();
    }
}
