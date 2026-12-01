using System.Security.Claims;
using Flowly.MessageInfrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Flowly.Jobs.Tests.Registration;

public class JobSubmitterIdentityRegistrationExtensionsTests
{
    public class AddJobSubmitterIdentity
    {
        [Fact]
        public void RegistersIdentityProviderReadingTheNameIdentifierOfTheCurrentUser()
        {
            var builder = new StubFlowlyBuilder(new ServiceCollection());
            var user = AuthenticatedUser(new Claim(ClaimTypes.NameIdentifier, "user-1"));

            builder.AddJobSubmitterIdentity(_ => user);

            using var serviceProvider = builder.Services.BuildServiceProvider();
            Assert.Equal("user-1", serviceProvider.GetRequiredService<IJobSubmitterIdentityProvider>().GetSubmittedBy());
        }

        [Fact]
        public void PassesTheServiceProviderToCurrentUser()
        {
            var builder = new StubFlowlyBuilder(new ServiceCollection());
            var user = AuthenticatedUser(new Claim(ClaimTypes.NameIdentifier, "user-1"));
            builder.Services.AddSingleton(new UserHolder(user));

            builder.AddJobSubmitterIdentity(services => services.GetRequiredService<UserHolder>().User);

            using var serviceProvider = builder.Services.BuildServiceProvider();
            Assert.Equal("user-1", serviceProvider.GetRequiredService<IJobSubmitterIdentityProvider>().GetSubmittedBy());
        }

        [Fact]
        public void WithIdentify_UsesItForTheSubmitter()
        {
            var builder = new StubFlowlyBuilder(new ServiceCollection());
            var user = AuthenticatedUser(new Claim("oid", "object-1"), new Claim(ClaimTypes.NameIdentifier, "user-1"));

            builder.AddJobSubmitterIdentity(_ => user, principal => principal.FindFirst("oid")?.Value);

            using var serviceProvider = builder.Services.BuildServiceProvider();
            Assert.Equal("object-1", serviceProvider.GetRequiredService<IJobSubmitterIdentityProvider>().GetSubmittedBy());
        }

        [Fact]
        public void CalledTwice_KeepsOnlyTheLastProvider()
        {
            var builder = new StubFlowlyBuilder(new ServiceCollection());

            builder
                .AddJobSubmitterIdentity(_ => AuthenticatedUser(new Claim(ClaimTypes.NameIdentifier, "first")))
                .AddJobSubmitterIdentity(_ => AuthenticatedUser(new Claim(ClaimTypes.NameIdentifier, "second")));

            using var serviceProvider = builder.Services.BuildServiceProvider();
            Assert.Equal("second", Assert.Single(serviceProvider.GetServices<IJobSubmitterIdentityProvider>()).GetSubmittedBy());
        }

        [Fact]
        public void WithNullCurrentUser_ThrowsArgumentNullException()
        {
            var builder = new StubFlowlyBuilder(new ServiceCollection());

            Assert.Throws<ArgumentNullException>(() => builder.AddJobSubmitterIdentity(null!));
        }
    }

    private static ClaimsPrincipal AuthenticatedUser(params Claim[] claims) => new(new ClaimsIdentity(claims, "test"));

    private sealed record UserHolder(ClaimsPrincipal User);

    private sealed class StubFlowlyBuilder(IServiceCollection services) : IFlowlyBuilder
    {
        public IServiceCollection Services => services;
        public IConfiguration Configuration => new ConfigurationBuilder().Build();
        public ITopologyNameResolver TopologyNameResolver => new KebabCaseTopologyNameResolver();
    }
}
