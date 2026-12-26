using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;

namespace Flowly.ManagementApi.Authorization;

internal sealed class RequirementClaimHandler : AuthorizationHandler<RequirementClaimRequirement>
{
    private const string RolesClaimType = "roles";
    private const string ScopeClaimType = "scp";
    private const string MappedScopeClaimType = "http://schemas.microsoft.com/identity/claims/scope";

    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, RequirementClaimRequirement requirement)
    {
        foreach (var claim in context.User.Claims)
        {
            if (IsRoleClaim(claim) && claim.Value == requirement.Value
                || IsScopeClaim(claim) && ContainsScope(claim.Value, requirement.Value))
            {
                context.Succeed(requirement);
                break;
            }
        }

        return Task.CompletedTask;
    }

    private static bool IsRoleClaim(Claim claim) => claim.Type is RolesClaimType or ClaimTypes.Role;

    private static bool IsScopeClaim(Claim claim) => claim.Type is ScopeClaimType or MappedScopeClaimType;

    private static bool ContainsScope(string scopeClaimValue, string requiredScope)
    {
        var span = scopeClaimValue.AsSpan();
        foreach (var range in span.Split(' '))
        {
            var token = span[range];
            if (!token.IsEmpty && token.Equals(requiredScope, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }
}
