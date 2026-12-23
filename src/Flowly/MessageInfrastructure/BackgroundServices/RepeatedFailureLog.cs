using Microsoft.Extensions.Logging;

namespace Flowly.MessageInfrastructure.BackgroundServices;

/// <summary>
///     Logs the failures of an operation that is repeated every few seconds or minutes without flooding the log while it keeps
///     failing: the first failure as an error with its exception, then a one-line warning at most once per
///     <see cref="ReminderInterval" />, and the recovery once. An operation that fails again shortly after it recovered is logged
///     without the stack trace. Not thread-safe: an instance belongs to one loop.
/// </summary>
internal sealed class RepeatedFailureLog(ILogger logger, TimeProvider timeProvider, string operation)
{
    internal static readonly TimeSpan ReminderInterval = TimeSpan.FromMinutes(5);

    private long? _exceptionLoggedAt;
    private long? _failingSince;
    private int _failureCount;
    private long _lastLoggedAt;

    public void Failed(Exception exception)
    {
        var now = timeProvider.GetTimestamp();
        _failureCount++;

        if (_failingSince is not { } failingSince)
        {
            _failingSince = now;
            _lastLoggedAt = now;
            LogFirstFailure(exception, now);

            return;
        }

        if (timeProvider.GetElapsedTime(_lastLoggedAt, now) < ReminderInterval)
            return;

        _lastLoggedAt = now;

        logger.LogWarning(
            "{Operation} still fails: {FailureCount} failures in {FailingFor}. Last error: {ErrorType}: {ErrorMessage}",
            operation,
            _failureCount,
            timeProvider.GetElapsedTime(failingSince, now),
            exception.GetType().Name,
            exception.Message);
    }

    public void Succeeded()
    {
        if (_failingSince is not { } failingSince)
            return;

        logger.LogInformation("{Operation} works again after {FailureCount} failure(s) in {FailingFor}", operation, _failureCount, timeProvider.GetElapsedTime(failingSince));

        _failingSince = null;
        _failureCount = 0;
    }

    private void LogFirstFailure(Exception exception, long now)
    {
        if (_exceptionLoggedAt is { } exceptionLoggedAt && timeProvider.GetElapsedTime(exceptionLoggedAt, now) < ReminderInterval)
        {
            logger.LogError("{Operation} failed again and will be retried: {ErrorType}: {ErrorMessage}", operation, exception.GetType().Name, exception.Message);

            return;
        }

        _exceptionLoggedAt = now;
        logger.LogError(exception, "{Operation} failed and will be retried", operation);
    }
}
