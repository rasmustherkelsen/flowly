using Flowly.DeadLetters.DatabaseModel;
using Flowly.MessageInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Flowly.DeadLetters.Tests.Registration;

public class SQLiteDeadLetterTrackingRegistrationExtensionTests
{
    public class AddSQLiteDeadLetterTracking
    {
        [Fact]
        public void WithUnconfiguredConnectionName_CompletesRegistration()
        {
            var builder = new StubFlowlyBuilder(new ServiceCollection());

            var exception = Record.Exception(() => builder.AddSQLiteDeadLetterTracking("FlowlyDeadLetters"));

            Assert.Null(exception);
        }

        [Fact]
        public void WithUnconfiguredConnectionName_ThrowsNamingTheConnectionStringOnFirstDatabaseAccess()
        {
            var builder = new StubFlowlyBuilder(new ServiceCollection());
            builder.AddSQLiteDeadLetterTracking("FlowlyDeadLetters");

            var exception = Assert.Throws<InvalidOperationException>(() => OpenConnection(builder.Services));

            Assert.Contains("Connection string 'FlowlyDeadLetters' is not configured", exception.Message);
        }

        [Fact]
        public void WithUnconfiguredConnectionName_ThrowsNamingTheConnectionStringOnMigration()
        {
            var builder = new StubFlowlyBuilder(new ServiceCollection());
            builder.AddSQLiteDeadLetterTracking("FlowlyDeadLetters");

            var exception = Assert.Throws<InvalidOperationException>(() => Migrate(builder.Services));

            Assert.Contains("Connection string 'FlowlyDeadLetters' is not configured", exception.Message);
        }

        [Fact]
        public void WithLiteralConnectionString_OpensTheConnection()
        {
            var builder = new StubFlowlyBuilder(new ServiceCollection());
            builder.AddSQLiteDeadLetterTracking($"Data Source={Guid.NewGuid()};Mode=Memory;Cache=Shared");

            var exception = Record.Exception(() => OpenConnection(builder.Services));

            Assert.Null(exception);
        }
    }

    public class AddDeadLetterTrackingClient
    {
        [Fact]
        public void WithUnconfiguredConnectionName_ThrowsNamingTheConnectionStringOnFirstDatabaseAccess()
        {
            var builder = new StubFlowlyBuilder(new ServiceCollection());
            SQLiteDeadLetterTrackingRegistrationExtension.AddDeadLetterTrackingClient(builder, "FlowlyDeadLetters");

            var exception = Assert.Throws<InvalidOperationException>(() => OpenConnection(builder.Services));

            Assert.Contains("Connection string 'FlowlyDeadLetters' is not configured", exception.Message);
        }
    }

    private static void OpenConnection(IServiceCollection services)
    {
        using var provider = services.BuildServiceProvider();
        using var context = provider.GetRequiredService<IDbContextFactory<DeadLetterDataContext>>().CreateDbContext();
        context.Database.OpenConnection();
    }

    private static void Migrate(IServiceCollection services)
    {
        using var provider = services.BuildServiceProvider();
        using var context = provider.GetRequiredService<IDbContextFactory<DeadLetterDataContext>>().CreateDbContext();
        context.Database.Migrate();
    }

    private sealed class StubFlowlyBuilder(IServiceCollection services) : IFlowlyBuilder
    {
        public IServiceCollection Services => services;
        public IConfiguration Configuration { get; } = new ConfigurationBuilder().Build();
        public ITopologyNameResolver TopologyNameResolver => new KebabCaseTopologyNameResolver();
    }
}
