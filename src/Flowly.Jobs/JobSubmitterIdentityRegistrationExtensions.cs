using System.Security.Claims;
using Flowly.Jobs.Senders;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Flowly.Jobs;

/// <summary>
///     Provides the extension method that records the current user as the submitter of queued jobs.
/// </summary>
public static class JobSubmitterIdentityRegistrationExtensions
{
    extension(IFlowlyBuilder flowlyBuilder)
    {
        /// <summary>
        ///     Registers a claims-based <see cref="IJobSubmitterIdentityProvider" />, so that
        ///     <see cref="IJobMessageSender.QueueJob{TMessage}(TMessage, JobSubmitOptions, CancellationToken)" /> and the other
        ///     <c>QueueJob</c> overload record the current user as <see cref="JobSubmitOptions.SubmittedBy" /> when the caller does
        ///     not set it. In an ASP.NET Core application pass
        ///     <c>services =&gt; services.GetRequiredService&lt;IHttpContextAccessor&gt;().HttpContext?.User</c> and register
        ///     <c>builder.Services.AddHttpContextAccessor()</c>. Replaces an <see cref="IJobSubmitterIdentityProvider" />
        ///     registered before.
        /// </summary>
        /// <remarks>
        ///     No user is available in SignalR hubs, interactive Blazor components, work that continues after the request
        ///     ended, hosted services and job handlers; pass <see cref="JobSubmitOptions.SubmittedBy" /> explicitly there.
        /// </remarks>
        /// <param name="currentUser">
        ///     Returns the user on whose behalf the job is queued, or <see langword="null" />. Called with the application's root
        ///     <see cref="IServiceProvider" />, synchronously before the first <see langword="await" /> of <c>QueueJob</c>.
        /// </param>
        /// <param name="identify">
        ///     Returns the submitter value for an authenticated user. Defaults to the value of the name identifier claim
        ///     (<see cref="ClaimTypes.NameIdentifier" />), or of the <c>sub</c> claim when inbound claim mapping is turned off;
        ///     never <see cref="System.Security.Principal.IIdentity.Name" />, which may be a display name. With Microsoft Entra ID
        ///     <c>sub</c> differs per app registration: return the <c>oid</c> claim when several applications share one job
        ///     tracker. A user that is <see langword="null" /> or not authenticated gives no submitter and
        ///     <paramref name="identify" /> is not called.
        /// </param>
        /// <returns>The same <see cref="IFlowlyBuilder" /> instance for further configuration.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="currentUser" /> is <see langword="null" />.</exception>
        public IFlowlyBuilder AddJobSubmitterIdentity(Func<IServiceProvider, ClaimsPrincipal?> currentUser, Func<ClaimsPrincipal, string?>? identify = null)
        {
            ArgumentNullException.ThrowIfNull(currentUser);

            flowlyBuilder.Services.RemoveAll<IJobSubmitterIdentityProvider>();
            flowlyBuilder.Services.AddSingleton<IJobSubmitterIdentityProvider>(serviceProvider => new ClaimsJobSubmitterIdentityProvider(
                serviceProvider,
                currentUser,
                identify ?? ClaimsJobSubmitterIdentityProvider.IdentifyByNameIdentifier));

            return flowlyBuilder;
        }
    }
}
