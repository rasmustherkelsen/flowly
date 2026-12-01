namespace Flowly.Jobs;

/// <summary>
///     The result of <see cref="IJobTrackingService.QuerySubmitters" />: one page of distinct submitters and, when requested, the
///     number of matches.
/// </summary>
/// <param name="Items">The distinct <see cref="JobSubmitOptions.SubmittedBy" /> values of the requested page, ordered by value.</param>
/// <param name="TotalCount">
///     The number of distinct submitters matching <see cref="JobSubmitterQuery.Prefix" /> regardless of paging, or
///     <see langword="null" /> when <see cref="JobSubmitterQuery.IncludeTotalCount" /> was not set.
/// </param>
public sealed record JobSubmitterPage(IReadOnlyList<string> Items, int? TotalCount);
