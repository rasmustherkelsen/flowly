namespace Flowly.Jobs.MessageHandlers;

internal static class JobStateRetryPolicy
{
    internal const int MaxRetries = 60;

    internal const int DelaySeconds = 10;
}
