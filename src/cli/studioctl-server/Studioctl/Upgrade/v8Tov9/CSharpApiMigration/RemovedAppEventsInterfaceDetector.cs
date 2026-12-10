using Altinn.Studio.Cli.Upgrade.ProjectFile;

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
/// <para>
/// Unlike <c>IProcessEnd</c>, v8 called <c>OnEndAppEvent</c> before it saved the ended process, so an
/// exception from it stopped the process from ending. <c>IOnProcessEndedHandler</c> runs after the save and
/// cannot, which is why the report sends such checks to validation or to the handlers of the task that leads
/// to the end event.
/// </para>
/// <para>
/// With a semantic model only Altinn's own types are reported, as in
/// <see cref="InternalizedServiceTypeDetector"/>. Without one the simple names are matched. A <c>Using</c>
/// item in the project file that names one of the types is reported either way, since no source file then
/// spells the name.
/// </para>
/// </remarks>
internal sealed class RemovedAppEventsInterfaceDetector
{
    private static readonly IReadOnlySet<string> _removedTypes = new HashSet<string>(StringComparer.Ordinal)
    {
        "IAppEvents",
        "DefaultAppEvents",
    };

    private static readonly IReadOnlySet<string> _removedTypeFullNames = new HashSet<string>(StringComparer.Ordinal)
    {
        "Altinn.App.Core.Internal.App.IAppEvents",
        "Altinn.App.Core.Implementation.DefaultAppEvents",
    };

    private const string Summary =
        "The removed IAppEvents interface is used by this app and must be ported by hand. Version 9 never "
        + "calls it. Move what OnEndAppEvent does to an IOnProcessEndedHandler in "
        + "Altinn.App.Core.Features.Process, which runs after the ended process is saved, however the process "
        + "ended. Put the logic in Execute(context); read and write instance data via "
        + "context.InstanceDataMutator instead of IDataClient/IInstanceClient (the Instance object is no longer "
        + "passed in, and there is no HttpContext); return a HandlerResult "
        + "(Success/FailedRetryable/FailedPermanent); register only one IOnProcessEndedHandler; and make the "
        + "handler idempotent, as the workflow engine may retry it. In version 8 an exception from "
        + "OnEndAppEvent stopped the process from ending. A failing IOnProcessEndedHandler cannot: it leaves "
        + "the ended instance processing until it is resumed. A check that must stop the process from ending "
        + "moves elsewhere. If the user can correct what it finds, make it validation, such as an "
        + "ITaskValidator for the task that leads to the end event: process/next then answers with the "
        + "validation errors, and the user can try again. Validation does not run for a service task or when "
        + "the user rejects the task. Any other such check moves to that task's IOnTaskEndingHandler, or to its "
        + "IOnTaskAbandoningHandler when a rejection ends the process. A failure there is not a message to the "
        + "user: process/next fails, and the instance stays in the task until the workflow is resumed. "
        + "Validation and these hooks run every time the task is left, and are not told where the process goes "
        + "next or which action the user took. When a gateway after the task can also lead to another task, the "
        + "check must itself tell whether this exit ends the process. It can repeat the gateway's condition "
        + "only if that reads data that is the same when the check runs: the ending handler runs after hidden "
        + "data and shadow fields are removed, and neither a validator nor a hook can read the action. "
        + "Otherwise put the check on a task that only the branch to the end event passes through. Do not port "
        + "the deletion of data types with autoDeleteOnProcessEnd from DefaultAppEvents: the app libraries do "
        + "that. Delete OnStartAppEvent, which version 8 never called either. Remember to remove the IAppEvents "
        + "DI registration. Usages found:";

    private readonly CSharpSourceScanner _scanner;
    private readonly string? _projectFile;

    /// <param name="scanner">The app's C# source.</param>
    /// <param name="projectFile">The app's project file, or <c>null</c> to look at the C# source only.</param>
    public RemovedAppEventsInterfaceDetector(CSharpSourceScanner scanner, string? projectFile = null)
    {
        _scanner = scanner;
        _projectFile = projectFile;
    }

    public MigrationResult Detect()
    {
        var matches = _scanner
            .Files.SelectMany(static file =>
                file.SemanticModel is { } semanticModel
                    ? CSharpSemanticQueries.AltinnTypeReferences(file, semanticModel, _removedTypes)
                    : CSharpSyntaxQueries
                        .TypesImplementing(file, _removedTypes)
                        .Concat(CSharpSyntaxQueries.TypeReferences(file, _removedTypes))
            )
            .Concat(ProjectFileUsings());

        return WarnOnlyDetector.Report(Summary, matches);
    }

    private IEnumerable<CSharpApiMatch> ProjectFileUsings()
    {
        if (_projectFile is null)
        {
            return [];
        }

        var fileName = Path.GetFileName(_projectFile);
        return ProjectGlobalUsings
            .ItemsNaming(_projectFile, _removedTypeFullNames)
            .Select(item => new CSharpApiMatch(fileName, item.Line, item.Name));
    }
}
