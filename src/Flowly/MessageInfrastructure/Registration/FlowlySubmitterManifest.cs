using Microsoft.Extensions.DependencyInjection;

namespace Flowly.MessageInfrastructure.Registration;

/// <summary>
///     A singleton that collects all submitter registrations made via <c>AddMessageSubmitter&lt;T&gt;</c>,
///     <c>AddEventSubmitter&lt;T&gt;</c>, <c>AddCallSubmitter&lt;T&gt;</c>, <c>AddJobSubmitter&lt;T&gt;</c> and
///     <c>AddMessageRecorder&lt;T&gt;</c>. Consumed by <c>Flowly.Dashboard</c> to expose a list of sendable message types
///     with their JSON schemas; it leaves out <see cref="SubmitterKind.Stream" /> entries and
///     Flowly's internal messages.
/// </summary>
public sealed class FlowlySubmitterManifest
{
    private readonly List<DeferredSubmitterRegistration> _submitters = [];

    /// <summary>
    ///     The submitter registrations collected during application configuration, at most one per message type.
    /// </summary>
    public IReadOnlyList<DeferredSubmitterRegistration> Submitters => _submitters;

    /// <summary>
    ///     Adds a submitter registration to the manifest. A registration for a
    ///     <see cref="DeferredSubmitterRegistration.MessageType" /> that is already present is silently ignored, except that
    ///     any other kind replaces a <see cref="SubmitterKind.Stream" /> entry, whatever the registration order. The
    ///     replacing registration is moved to the end of <see cref="Submitters" />, as if the stream entry had never been added.
    /// </summary>
    /// <param name="registration">The submitter registration to add.</param>
    public void Add(DeferredSubmitterRegistration registration)
    {
        var existingIndex = _submitters.FindIndex(s => s.MessageType == registration.MessageType);

        if (existingIndex < 0)
        {
            _submitters.Add(registration);
        }
        else if (_submitters[existingIndex].Kind is SubmitterKind.Stream && registration.Kind is not SubmitterKind.Stream)
        {
            _submitters.RemoveAt(existingIndex);
            _submitters.Add(registration);
        }
    }

    internal static FlowlySubmitterManifest GetOrCreate(IServiceCollection services)
    {
        var existing = services
            .Where(s => s.ImplementationInstance is FlowlySubmitterManifest)
            .Select(s => (FlowlySubmitterManifest)s.ImplementationInstance!)
            .FirstOrDefault();

        if (existing is not null)
            return existing;

        var manifest = new FlowlySubmitterManifest();
        services.AddSingleton(manifest);
        return manifest;
    }
}
