using System.Diagnostics.CodeAnalysis;
using Flowly.Jobs;

namespace Flowly.Dashboard;

internal static class JobQueryParameters
{
    public static bool TryParse(
        string? submittedBy,
        string? correlationId,
        bool withoutCorrelationId,
        string? jobTypeName,
        string[]? states,
        int? skip,
        int? take,
        int maxTake,
        [NotNullWhen(true)] out JobQuery? jobQuery,
        [NotNullWhen(false)] out string? error)
    {
        jobQuery = null;
        error = Validate(correlationId, withoutCorrelationId, skip, take, maxTake);
        if (error is not null)
            return false;

        var parsedStates = new List<JobState>();

        foreach (var state in (states ?? []).Where(state => !string.IsNullOrEmpty(state)))
        {
            if (!TryParseState(state, out var jobState))
            {
                error = $"'{state}' is not a job state. Use one of: {string.Join(", ", Enum.GetNames<JobState>())}.";
                return false;
            }

            parsedStates.Add(jobState);
        }

        jobQuery = (NullIfBlank(submittedBy) is { } user ? JobQuery.ForUser(user) : JobQuery.All()) with
        {
            CorrelationId = NullIfBlank(correlationId),
            WithoutCorrelationId = withoutCorrelationId,
            JobTypeName = NullIfBlank(jobTypeName),
            States = parsedStates.Count > 0 ? parsedStates.Distinct().ToArray() : null,
            Skip = skip ?? 0,
            Take = take,
            IncludeTotalCount = take is not null
        };

        return true;
    }

    private static string? Validate(string? correlationId, bool withoutCorrelationId, int? skip, int? take, int maxTake)
    {
        if (skip < 0)
            return "skip must be zero or greater.";

        if (take < 1 || take > maxTake)
            return $"take must be between 1 and {maxTake}.";

        return withoutCorrelationId && NullIfBlank(correlationId) is not null
            ? "correlationId cannot be combined with withoutCorrelationId."
            : null;
    }

    private static bool TryParseState(string state, out JobState jobState)
    {
        var name = Enum.GetNames<JobState>().FirstOrDefault(name => string.Equals(name, state, StringComparison.OrdinalIgnoreCase));
        jobState = name is null ? default : Enum.Parse<JobState>(name);

        return name is not null;
    }

    private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}
