namespace Flowly.Dashboard.Tests.Fakes;

internal sealed record RecordedSubmission(Type MessageType, object? Message, CancellationToken CancellationToken, IReadOnlyDictionary<string, string>? CustomProperties);
