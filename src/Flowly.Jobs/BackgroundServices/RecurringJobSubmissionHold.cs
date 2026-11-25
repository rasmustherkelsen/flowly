using Flowly.Jobs.Model;

namespace Flowly.Jobs.BackgroundServices;

/// <summary>
///     Keeps the scheduler from triggering a recurring job repeatedly around a failure. The trigger of a submission that failed may
///     have reached the broker all the same, and the start of a job submitted just before the database became unavailable may not be
///     recorded yet. Such a job is not submitted again for <see cref="HoldTime" /> unless its record changes in the meantime, which
///     shows that the trigger was received. Without failures nothing is held. Not thread-safe: an instance belongs to one loop.
/// </summary>
internal sealed class RecurringJobSubmissionHold(TimeProvider timeProvider)
{
    internal static readonly TimeSpan HoldTime = TimeSpan.FromMinutes(1);

    private readonly Dictionary<Guid, Submission> _submissions = new();

    public bool IsHeld(RecurringJob recurringJob)
        => _submissions.TryGetValue(recurringJob.JobId, out var submission)
           && submission.HeldSince is { } heldSince
           && submission.Started == recurringJob.Started
           && submission.Completed == recurringJob.Completed
           && timeProvider.GetElapsedTime(heldSince) < HoldTime;

    public void Submitting(RecurringJob recurringJob)
        => _submissions[recurringJob.JobId] = new Submission(recurringJob.Started, recurringJob.Completed);

    public void SubmissionFailed(RecurringJob recurringJob)
        => _submissions[recurringJob.JobId] = new Submission(recurringJob.Started, recurringJob.Completed) { HeldSince = timeProvider.GetTimestamp() };

    public void DatabaseRecovered()
    {
        foreach (var submission in _submissions.Values)
        {
            submission.HeldSince ??= timeProvider.GetTimestamp();
        }
    }

    private sealed class Submission(DateTimeOffset? started, DateTimeOffset? completed)
    {
        public DateTimeOffset? Started { get; } = started;

        public DateTimeOffset? Completed { get; } = completed;

        public long? HeldSince { get; set; }
    }
}
