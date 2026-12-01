using System.Security.Claims;

namespace Flowly.Jobs.Senders;

internal class ClaimsJobSubmitterIdentityProvider(
    IServiceProvider serviceProvider,
    Func<IServiceProvider, ClaimsPrincipal?> currentUser,
    Func<ClaimsPrincipal, string?> identify) : IJobSubmitterIdentityProvider
{
    public const string SubjectClaimType = "sub";

    public string? GetSubmittedBy()
        => currentUser(serviceProvider) is { Identity.IsAuthenticated: true } principal
            ? identify(principal)
            : null;

    public static string? IdentifyByNameIdentifier(ClaimsPrincipal principal)
        => principal.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? principal.FindFirst(SubjectClaimType)?.Value;
}
