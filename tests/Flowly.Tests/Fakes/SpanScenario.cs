using System.Collections.Concurrent;
using System.Diagnostics;
using Flowly.MessageInfrastructure.StreamPartitions;
using Flowly.MessageInfrastructure.Telemetry;

namespace Flowly.Tests.Fakes;

public enum SpanAvailability
{
    Started,
    NoListener,
    DroppedInsideHandlerSpan
}

internal sealed class SpanScenario : IDisposable
{
    private const string EnclosingQueueName = "enclosing";
    private const string OutcomeTag = "outcome";

    private readonly ConcurrentQueue<Activity> _stoppedActivities = new();
    private readonly HandlerInstrumentation _enclosingInstrumentation = new(new StreamPartitionStateRegistry(TimeProvider.System));
    private readonly SpanAvailability _spanAvailability;
    private readonly ActivityListener? _activityListener;
    private readonly Activity _enclosingActivity;

    public SpanScenario(SpanAvailability spanAvailability)
    {
        _spanAvailability = spanAvailability;

        if (spanAvailability != SpanAvailability.NoListener)
        {
            _activityListener = new ActivityListener
            {
                ShouldListenTo = source => source.Name == FlowlyInstrumentationConstants.ActivitySourceName,
                Sample = (ref ActivityCreationOptions<ActivityContext> options) => IsSampled(options.Name) ? ActivitySamplingResult.AllDataAndRecorded : ActivitySamplingResult.None,
                ActivityStopped = _stoppedActivities.Enqueue
            };
            ActivitySource.AddActivityListener(_activityListener);
        }

        _enclosingActivity = spanAvailability == SpanAvailability.DroppedInsideHandlerSpan
            ? _enclosingInstrumentation.StartHandling("EnclosingHandler", EnclosingQueueName, "fake", MessageProperties.Empty)!
            : new Activity("caller") { ActivityTraceFlags = ActivityTraceFlags.Recorded }.Start();
    }

    public Activity AssertOutcome(string spanName, string outcome)
    {
        AssertUntouched(_enclosingActivity);

        if (_spanAvailability != SpanAvailability.Started)
        {
            Assert.DoesNotContain(_stoppedActivities, activity => activity.DisplayName == spanName);
            return _enclosingActivity;
        }

        var span = Assert.Single(_stoppedActivities, activity => activity.DisplayName == spanName);
        Assert.Equal(outcome, span.GetTagItem(OutcomeTag));
        Assert.Equal(outcome is "failed" or "halted" ? ActivityStatusCode.Error : ActivityStatusCode.Unset, span.Status);
        return span;
    }

    public static void AssertUntouched(Activity activity)
    {
        Assert.Null(activity.GetTagItem(OutcomeTag));
        Assert.Equal(ActivityStatusCode.Unset, activity.Status);
        Assert.Empty(activity.Events);
    }

    public void Dispose()
    {
        _enclosingActivity.Dispose();
        _activityListener?.Dispose();
        _enclosingInstrumentation.Dispose();
    }

    private bool IsSampled(string spanName) => _spanAvailability == SpanAvailability.Started || spanName.EndsWith($" {EnclosingQueueName}", StringComparison.Ordinal);
}
