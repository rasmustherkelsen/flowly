namespace Flowly.Jobs;

/// <summary>
///     The result of <see cref="IJobTrackingService.QueryJobs" />: one page of jobs and, when requested, the number of matches.
/// </summary>
/// <param name="Items">
///     The jobs of the requested page, newest first by <see cref="JobInfo.Created" /> with the <see cref="JobInfo.JobIdentifier" />
///     as tie-breaker. Empty when nothing matches or <see cref="JobQuery.Skip" /> is beyond the last match.
/// </param>
/// <param name="TotalCount">
///     The number of jobs matching the filters regardless of paging, or <see langword="null" /> when
///     <see cref="JobQuery.IncludeTotalCount" /> was not set.
/// </param>
public sealed record JobPage(IReadOnlyList<JobInfo> Items, int? TotalCount);
