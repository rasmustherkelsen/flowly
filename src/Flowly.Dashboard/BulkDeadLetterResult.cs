namespace Flowly.Dashboard;

internal sealed record BulkDeadLetterFailure(string MessageId, string Error);

internal sealed record BulkDeadLetterResult(IReadOnlyList<string> Succeeded, IReadOnlyList<BulkDeadLetterFailure> Failed);
