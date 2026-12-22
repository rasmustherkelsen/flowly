namespace Flowly.Dashboard;

internal sealed record BulkDeadLetterRequest(IReadOnlyList<string>? MessageIds);
