using WorkflowEngine.Models;

namespace WorkflowEngine.Data.Constants;

internal static class PersistentItemStatusMap
{
    /// <summary>
    /// Non-terminal states, including <see cref="PersistentItemStatus.Held"/> — wider than
    /// <see cref="Fetchable"/>. Also enqueue admission control: the active-workflow count derives from it, so
    /// a held receiver consumes admission budget for as long as its mailbox stays open.
    /// </summary>
    public static IReadOnlyCollection<PersistentItemStatus> Incomplete =>
        [
            PersistentItemStatus.Enqueued,
            PersistentItemStatus.Processing,
            PersistentItemStatus.Requeued,
            PersistentItemStatus.Waiting,
            PersistentItemStatus.Held,
        ];

    /// <summary>
    /// The statuses the fetch gate can claim: excludes <see cref="PersistentItemStatus.Processing"/> (already
    /// claimed) and <see cref="PersistentItemStatus.Held"/> (released only by the event it waits on).
    /// </summary>
    /// <remarks>
    /// Both the partial index and <c>FetchAndLockWorkflows</c> read this set via
    /// <see cref="FetchableSqlList"/>, so neither can drift from it.
    /// </remarks>
    public static IReadOnlyCollection<PersistentItemStatus> Fetchable =>
        [PersistentItemStatus.Enqueued, PersistentItemStatus.Requeued, PersistentItemStatus.Waiting];

    public static IReadOnlyCollection<PersistentItemStatus> Successful => [PersistentItemStatus.Completed];

    /// <summary>
    /// Unsuccessful terminal states that condemn dependents to <see cref="PersistentItemStatus.DependencyFailed"/>.
    /// <see cref="PersistentItemStatus.Abandoned"/> is deliberately absent: an abandoned workflow is
    /// terminal but its failure has been written off, so it no longer gates anything.
    /// </summary>
    public static IReadOnlyCollection<PersistentItemStatus> Failed =>
        [PersistentItemStatus.Canceled, PersistentItemStatus.Failed, PersistentItemStatus.DependencyFailed];

    public static IReadOnlyCollection<PersistentItemStatus> Finished =>
        [.. Successful, .. Failed, PersistentItemStatus.Abandoned];

    /// <summary>
    /// <see cref="Finished"/> as a comma-separated list of integer literals, for interpolation into
    /// raw SQL <c>IN (...)</c> clauses and partial index filters. A compile-time constant so the
    /// interpolating command texts stay constant too (CA2100 requires provably-constant SQL);
    /// PersistentItemStatusMapTests pins it to <see cref="ToSqlList"/> of the map property.
    /// </summary>
    public const string FinishedSqlList = "3, 4, 5, 6, 7";

    /// <summary>
    /// <see cref="Incomplete"/> as a comma-separated list of integer literals.
    /// Same constancy contract as <see cref="FinishedSqlList"/>.
    /// </summary>
    public const string IncompleteSqlList = "0, 1, 2, 8, 9";

    /// <summary>
    /// <see cref="Fetchable"/> as integer literals, interpolated into the partial index filter so the index
    /// and the set cannot drift. Same constancy contract as <see cref="FinishedSqlList"/>.
    /// </summary>
    public const string FetchableSqlList = "0, 2, 8";

    /// <summary>
    /// <see cref="Failed"/> as integer literals, interpolated into the partial index backing the
    /// collections discovery scan so the index and the set cannot drift.
    /// Same constancy contract as <see cref="FinishedSqlList"/>.
    /// </summary>
    public const string FailedSqlList = "4, 5, 6";

    /// <summary>
    /// <see cref="PersistentItemStatus.Enqueued"/> as an integer literal, for interpolation
    /// into compile-time-constant SQL. Same constancy contract as <see cref="FinishedSqlList"/>.
    /// </summary>
    public const string EnqueuedSqlLiteral = "0";

    /// <summary>
    /// <see cref="PersistentItemStatus.Processing"/> as an integer literal, for interpolation
    /// into compile-time-constant SQL. Same constancy contract as <see cref="FinishedSqlList"/>.
    /// </summary>
    public const string ProcessingSqlLiteral = "1";

    /// <summary>
    /// <see cref="PersistentItemStatus.Failed"/> alone as an integer literal, unlike <see cref="FailedSqlList"/>,
    /// which is the set of unsuccessful terminal states. For interpolation into compile-time-constant SQL, and a
    /// literal rather than a parameter, so the planner can prove that the failure grouping and selection fit the
    /// partial index over that set. Same constancy contract as <see cref="FinishedSqlList"/>.
    /// </summary>
    public const string FailedSqlLiteral = "4";

    /// <summary>
    /// <see cref="PersistentItemStatus.Requeued"/> as an integer literal, for interpolation
    /// into compile-time-constant SQL. Same constancy contract as <see cref="FinishedSqlList"/>.
    /// </summary>
    public const string RequeuedSqlLiteral = "2";

    /// <summary>
    /// <see cref="PersistentItemStatus.Completed"/> as an integer literal, for interpolation
    /// into compile-time-constant SQL. Same constancy contract as <see cref="FinishedSqlList"/>.
    /// </summary>
    public const string CompletedSqlLiteral = "3";

    /// <summary>
    /// Renders a status set as a comma-separated list of integer literals, in ascending order
    /// (e.g. <c>"3, 4, 5, 6, 7"</c>). Raw SQL interpolates the <c>*SqlList</c> constants above
    /// (which tests pin to this rendering) so the sets cannot drift apart when a status is added.
    /// </summary>
    public static string ToSqlList(IReadOnlyCollection<PersistentItemStatus> statuses) =>
        string.Join(", ", statuses.Select(s => (int)s).Order());
}
