namespace Altinn.Studio.Cli.Upgrade.v8Tov9.CSharpApiMigration;

/// <summary>
/// Warn-only detector for the removed <c>IAppEvents</c> interface and its default implementation
/// <c>DefaultAppEvents</c>. v8 called <c>OnEndAppEvent</c> when a process ended and never called
/// <c>OnStartAppEvent</c>. v9 calls neither, so the code moves to <c>IOnProcessEndedHandler</c> in
/// <c>Altinn.App.Core.Features.Process</c>. The rewrite is not mechanical, for the same reasons as for
/// <c>IProcessEnd</c> (see <see cref="RemovedProcessEndInterfaceDetector"/>), so this only reports the usages
/// a developer must port by hand, including the DI registrations.
/// </summary>
/// <remarks>
/// Unlike <c>IProcessEnd</c>, v8 called <c>OnEndAppEvent</c> before it saved the ended process, so an
/// exception from it stopped the process from ending. <c>IOnProcessEndedHandler</c> runs after the save and
/// cannot, which is why the report sends such checks to the handlers of the task that leads to the end event.
/// </remarks>
internal sealed class RemovedAppEventsInterfaceDetector
{
    private static readonly IReadOnlySet<string> _removedTypes = new HashSet<string>(StringComparer.Ordinal)
    {
        "IAppEvents",
        "DefaultAppEvents",
    };

    private const string Summary =
        "The removed IAppEvents interface is used by this app and must be ported by hand. Version 9 never calls it. "
        + "Move what OnEndAppEvent does to an IOnProcessEndedHandler in Altinn.App.Core.Features.Process, which runs "
        + "after the ended process is saved, however the process ended. In version 8 an exception from "
        + "OnEndAppEvent stopped the process from ending. A failing IOnProcessEndedHandler cannot: it leaves the "
        + "ended instance processing until it is resumed. Move a check that must stop the process from ending to "
        + "the IOnTaskEndingHandler of the task that leads to the end event, or to that task's "
        + "IOnTaskAbandoningHandler when a rejection ends the process. Those run every time the task is left, and "
        + "are not told where the process goes next or which action the user took. When a gateway after the task "
        + "can also lead to another task, the check must itself tell whether this exit ends the process. It can "
        + "repeat the gateway's condition only if that reads data that is the same when the hook runs: the ending "
        + "handler runs after hidden data and shadow fields are removed, and no hook can read the action. "
        + "Otherwise put the check in a hook of a task that only the branch to the end event passes through. "
        + "Put the logic in Execute(context); read and "
        + "write instance data via context.InstanceDataMutator instead of IDataClient/IInstanceClient (the Instance "
        + "object is no longer passed in, and there is no HttpContext); return a HandlerResult "
        + "(Success/FailedRetryable/FailedPermanent); register only one IOnProcessEndedHandler; "
        + "and make the handler idempotent, as the workflow engine may retry it. "
        + "Do not port the deletion of data types with autoDeleteOnProcessEnd from DefaultAppEvents: the app "
        + "libraries do that. Delete OnStartAppEvent, which version 8 never called either. "
        + "Remember to remove the IAppEvents DI registration. Usages found:";

    private readonly CSharpSourceScanner _scanner;

    public RemovedAppEventsInterfaceDetector(CSharpSourceScanner scanner)
    {
        _scanner = scanner;
    }

    public MigrationResult Detect()
    {
        var matches = _scanner.Files.SelectMany(file =>
            CSharpSyntaxQueries
                .TypesImplementing(file, _removedTypes)
                .Concat(CSharpSyntaxQueries.TypeReferences(file, _removedTypes))
        );

        return WarnOnlyDetector.Report(Summary, matches);
    }
}
