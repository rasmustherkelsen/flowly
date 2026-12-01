namespace Flowly.Jobs;

/// <summary>
///     Describes which submitters <see cref="IJobTrackingService.QuerySubmitters" /> returns: an optional prefix, a page
///     (<see cref="DefaultTake" /> submitters unless <see cref="Take" /> is set) and whether the total number of matches is wanted as
///     well. Results are ordered by the submitter value.
/// </summary>
/// <remarks>
///     The result lists every user who submitted a one-time job, so only offer it to administrators. The prefix comparison, the
///     distinct values and the order follow the database: SQL Server's default collation ignores case and trailing spaces (values
///     differing only in those are returned once), SQLite's prefix search ignores ASCII case while its order does not, and
///     PostgreSQL compares exactly and orders by its collation.
/// </remarks>
public sealed record JobSubmitterQuery
{
    /// <summary>
    ///     The page size applied when <see cref="Take" /> is <see langword="null" />: <c>100</c>.
    /// </summary>
    public const int DefaultTake = 100;

    private readonly int _skip;
    private readonly int? _take;

    /// <summary>
    ///     Only submitters whose value starts with this text. <see langword="null" /> or empty (the default) does not filter.
    /// </summary>
    public string? Prefix { get; init; }

    /// <summary>
    ///     The number of matching submitters to skip before the page starts. Defaults to <c>0</c>.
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
    ///     The maximum number of submitters in the page. <see langword="null" /> (the default) returns at most
    ///     <see cref="DefaultTake" /> (<c>100</c>); <c>0</c> returns none, which together with <see cref="IncludeTotalCount" /> is a
    ///     count-only query.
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
    ///     When <see langword="true" />, <see cref="JobSubmitterPage.TotalCount" /> holds the number of matching submitters regardless
    ///     of <see cref="Skip" /> and <see cref="Take" />, which costs one extra count query. Defaults to <see langword="false" />.
    /// </summary>
    public bool IncludeTotalCount { get; init; }

    internal int EffectiveTake => _take ?? DefaultTake;
}
