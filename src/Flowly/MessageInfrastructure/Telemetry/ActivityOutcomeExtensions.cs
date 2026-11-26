using System.Diagnostics;

namespace Flowly.MessageInfrastructure.Telemetry;

/// <summary>
///     Sets the outcome of an operation on the span Flowly started for it. The span is passed explicitly and is
///     <see langword="null" /> when it was not started (no listener, or dropped by the sampler), so an outcome never lands on the
///     activity that happens to be <see cref="Activity.Current" />: the caller's, the user's, or an enclosing Flowly span.
/// </summary>
internal static class ActivityOutcomeExtensions
{
    private const string OutcomeTag = "outcome";

    internal static void MarkSucceeded(this Activity? activity) => activity?.SetTag(OutcomeTag, "success");

    internal static void MarkRetried(this Activity? activity) => activity?.SetTag(OutcomeTag, "retry");

    internal static void MarkFailed(this Activity? activity)
    {
        activity?.SetStatus(ActivityStatusCode.Error);
        activity?.SetTag(OutcomeTag, "failed");
    }

    internal static void MarkLateCallResponse(this Activity? activity) => activity?.AddEvent(new ActivityEvent("flowly.call.response.late"));

    internal static void MarkHalted(this Activity? activity, string reason)
    {
        activity?.SetStatus(ActivityStatusCode.Error);
        activity?.SetTag(OutcomeTag, "halted");
        activity?.AddEvent(new ActivityEvent("flowly.stream.halted", tags: new ActivityTagsCollection { { "reason", reason } }));
    }
}
