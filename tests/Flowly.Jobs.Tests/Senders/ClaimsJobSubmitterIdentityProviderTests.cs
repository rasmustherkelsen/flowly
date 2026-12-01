using System.Security.Claims;
using Flowly.Jobs.Senders;
using Microsoft.Extensions.DependencyInjection;

namespace Flowly.Jobs.Tests.Senders;

public class ClaimsJobSubmitterIdentityProviderTests
{
    public class GetSubmittedBy
    {
        [Fact]
        public void WithNoUser_ReturnsNull()
        {
            var claimsJobSubmitterIdentityProvider = CreateProvider(null);

            Assert.Null(claimsJobSubmitterIdentityProvider.GetSubmittedBy());
        }

        [Fact]
        public void WithUnauthenticatedUser_ReturnsNullWithoutCallingIdentify()
        {
            var identifyCalled = false;
            var claimsJobSubmitterIdentityProvider = new ClaimsJobSubmitterIdentityProvider(
                new ServiceCollection().BuildServiceProvider(),
                _ => new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "user-1")])),
                _ =>
                {
                    identifyCalled = true;
                    return "user-1";
                });

            Assert.Null(claimsJobSubmitterIdentityProvider.GetSubmittedBy());
            Assert.False(identifyCalled);
        }

        [Fact]
        public void WithNameIdentifierClaim_ReturnsIt()
        {
            var claimsJobSubmitterIdentityProvider = CreateProvider(AuthenticatedUser(new Claim(ClaimTypes.NameIdentifier, "user-1"), new Claim("sub", "subject-1")));

            Assert.Equal("user-1", claimsJobSubmitterIdentityProvider.GetSubmittedBy());
        }

        [Fact]
        public void WithOnlySubClaim_ReturnsIt()
        {
            var claimsJobSubmitterIdentityProvider = CreateProvider(AuthenticatedUser(new Claim("sub", "subject-1")));

            Assert.Equal("subject-1", claimsJobSubmitterIdentityProvider.GetSubmittedBy());
        }

        [Fact]
        public void WithOnlyNameClaim_ReturnsNull()
        {
            var claimsJobSubmitterIdentityProvider = CreateProvider(AuthenticatedUser(new Claim(ClaimTypes.Name, "Jane Doe")));

            Assert.Null(claimsJobSubmitterIdentityProvider.GetSubmittedBy());
        }
    }

    private static ClaimsJobSubmitterIdentityProvider CreateProvider(ClaimsPrincipal? user)
        => new(new ServiceCollection().BuildServiceProvider(), _ => user, ClaimsJobSubmitterIdentityProvider.IdentifyByNameIdentifier);

    private static ClaimsPrincipal AuthenticatedUser(params Claim[] claims) => new(new ClaimsIdentity(claims, "test"));
}
