namespace Flowly.Jobs;

/// <summary>
///     Describes which one-time jobs <see cref="IJobTrackingService.QueryJobs" />, <see cref="IJobTrackingService.QueryJobGroups" />
///     and <see cref="IJobTrackingService.GetJob" /> see: whose jobs (<see cref="ForUser" /> or <see cref="All" />), optional
///     filters, a page (<see cref="DefaultTake" /> rows unless <see cref="Take" /> is set) and whether the total number of matches is
///     wanted as well. Recurring jobs are never included.
/// </summary>
/// <remarks>
///     <para>
///         A query can only be created with <see cref="ForUser" /> or <see cref="All" />; the filters and the page are set with a
///         <see langword="with" /> expression, for example
///         <c>JobQuery.ForUser(userId) with { CorrelationId = batchId, Take = 20 }</c>. <see cref="SubmittedBy" /> cannot be changed
///         afterwards, so a missing user id can never turn into a query for everyone's jobs.
///     </para>
///     <para>
///         Flowly filters, it does not authorize: the host application takes the user id from the signed-in user (the same value
///         it passes as <see cref="JobSubmitOptions.SubmittedBy" /> or its <see cref="IJobSubmitterIdentityProvider" /> supplies) and
///         decides who may use <see cref="All" />. The user filter applies to every job row, also within a group, so knowing the
///         correlation id or job id of another user's jobs reveals nothing.
///     </para>
///     <para>
///         All filters are exact matches combined with AND; a filter left at its default does not restrict the result. The text
///         comparisons, the grouping by correlation id and the order follow the collation of the database: SQL Server's default
///         collation ignores case and trailing spaces, so <c>alice</c>, <c>Alice</c> and <c>alice </c> are the same user there,
///         while PostgreSQL and SQLite compare exactly. <see cref="IJobTrackingService.GetJob" /> applies the filters and ignores
///         <see cref="Skip" />, <see cref="Take" /> and <see cref="IncludeTotalCount" />.
///     </para>
/// </remarks>
public sealed record JobQuery
{
    /// <summary>
    ///     The page size applied when <see cref="Take" /> is <see langword="null" />: <c>100</c>.
    /// </summary>
    public const int DefaultTake = 100;

    private readonly string? _correlationId;
    private readonly bool _withoutCorrelationId;
    private readonly int _skip;
    private readonly int? _take;

    private JobQuery()
    {
    }

    /// <summary>
    ///     Only the jobs submitted by <see cref="ForUser" />'s user, compared with the stored
    ///     <see cref="JobSubmitOptions.SubmittedBy" />, or <see langword="null" /> for a query created with <see cref="All" />.
    ///     Cannot be changed after the query is created.
    /// </summary>
    public string? SubmittedBy { get; private init; }

    /// <summary>
    ///     Only jobs queued with this <see cref="JobSubmitOptions.CorrelationId" />. <see langword="null" /> (the default) does not
    ///     filter on the correlation id.
    /// </summary>
    /// <exception cref="ArgumentException">The value is set together with <see cref="WithoutCorrelationId" />.</exception>
    public string? CorrelationId
    {
        get => _correlationId;
        init
        {
            if (value is not null && _withoutCorrelationId)
            {
                throw new ArgumentException($"{nameof(CorrelationId)} cannot be combined with {nameof(WithoutCorrelationId)}.", nameof(CorrelationId));
            }

            _correlationId = value;
        }
    }

    /// <summary>
    ///     When <see langword="true" />, only jobs queued without a correlation id. Defaults to <see langword="false" />. Cannot be
    ///     combined with <see cref="CorrelationId" />, and <see cref="IJobTrackingService.QueryJobGroups" /> rejects it, since
    ///     groups are formed by correlation id.
    /// </summary>
    /// <exception cref="ArgumentException">The value is set together with <see cref="CorrelationId" />.</exception>
    public bool WithoutCorrelationId
    {
        get => _withoutCorrelationId;
        init
        {
            if (value && _correlationId is not null)
            {
                throw new ArgumentException($"{nameof(WithoutCorrelationId)} cannot be combined with {nameof(CorrelationId)}.", nameof(WithoutCorrelationId));
            }

            _withoutCorrelationId = value;
        }
    }

    /// <summary>
    ///     Only jobs of this type, matching <see cref="IJobMessage.JobTypeName" />. <see langword="null" /> (the default) does not
    ///     filter on the job type.
    /// </summary>
    public string? JobTypeName { get; init; }

    /// <summary>
    ///     Only jobs in one of these states. <see langword="null" /> or empty (the default) does not filter on the state. For
    ///     <see cref="IJobTrackingService.QueryJobGroups" /> it selects the groups with at least one job in one of these states,
    ///     while the counts of a group still cover all its jobs ("40 of 100 done"). <see cref="JobState.Started" /> includes jobs
    ///     waiting for a retry.
    /// </summary>
    public IReadOnlyCollection<JobState>? States { get; init; }

    /// <summary>
    ///     The number of matching rows to skip before the page starts, counted in the result order. Defaults to <c>0</c>. A value
    ///     beyond the number of matches yields an empty page.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative.</exception>
    public int Skip
    {
        get => _skip;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            _skip = value;
        }
    }

    /// <summary>
    ///     The maximum number of rows in the page. <see langword="null" /> (the default) returns at most <see cref="DefaultTake" />
    ///     (<c>100</c>) rows after <see cref="Skip" />; <c>0</c> returns no rows, which together with <see cref="IncludeTotalCount" />
    ///     is a count-only query.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative.</exception>
    public int? Take
    {
        get => _take;
        init
        {
            if (value is { } take)
            {
                ArgumentOutOfRangeException.ThrowIfNegative(take);
            }

            _take = value;
        }
    }

    /// <summary>
    ///     When <see langword="true" />, the page's total count holds the number of matching rows regardless of <see cref="Skip" />
    ///     and <see cref="Take" />, which costs one extra count query. Defaults to <see langword="false" />.
    /// </summary>
    public bool IncludeTotalCount { get; init; }

    internal int EffectiveTake => _take ?? DefaultTake;

    internal IReadOnlyCollection<JobState>? EffectiveStates => States is { Count: > 0 } ? States : null;

    /// <summary>
    ///     Creates a query for the jobs submitted by one user.
    /// </summary>
    /// <param name="submittedBy">
    ///     The user's id as stored in <see cref="JobSubmitOptions.SubmittedBy" />, taken by the host application from the signed-in
    ///     user, never from request input the user controls.
    /// </param>
    /// <returns>A <see cref="JobQuery" /> without further filters, restricted to <paramref name="submittedBy" />'s jobs.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="submittedBy" /> is <see langword="null" />.</exception>
    /// <exception cref="ArgumentException"><paramref name="submittedBy" /> is empty or consists only of white space.</exception>
    public static JobQuery ForUser(string submittedBy)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(submittedBy);

        return new JobQuery { SubmittedBy = submittedBy };
    }

    /// <summary>
    ///     Creates a query for the jobs of every user, including jobs without a submitter. Only use it for administrators.
    /// </summary>
    /// <returns>A <see cref="JobQuery" /> without filters.</returns>
    public static JobQuery All() => new();

    internal void EnsureGroupable()
    {
        if (WithoutCorrelationId)
        {
            throw new ArgumentException($"Job groups are formed by correlation id; {nameof(WithoutCorrelationId)} cannot be used to query job groups.", "jobQuery");
        }
    }
}
