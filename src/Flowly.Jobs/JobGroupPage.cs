namespace Flowly.Jobs;

/// <summary>
///     The result of <see cref="IJobTrackingService.QueryJobGroups" />: one page of job groups and, when requested, the number of
///     matching groups.
/// </summary>
/// <param name="Items">
///     The groups of the requested page, newest first by <see cref="JobGroupInfo.FirstCreated" /> with the correlation id and the
///     job type name as tie-breakers. Empty when nothing matches or <see cref="JobQuery.Skip" /> is beyond the last match.
/// </param>
/// <param name="TotalCount">
///     The number of groups matching the filters regardless of paging, or <see langword="null" /> when
///     <see cref="JobQuery.IncludeTotalCount" /> was not set.
/// </param>
public sealed record JobGroupPage(IReadOnlyList<JobGroupInfo> Items, int? TotalCount);
