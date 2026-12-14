namespace Altinn.Studio.Cli.Upgrade.v8Tov9.CSharpApiMigration;

/// <summary>
/// Warn-only detector for the removed v8 <c>IProcessEnd</c> interface (namespace <c>Altinn.App.Core.Features</c>).
/// In v9 the process-end logic moves to <c>IOnProcessEndedHandler</c> in <c>Altinn.App.Core.Features.Process</c>,
/// which runs after the end is saved, however the process ended. The rewrite is not mechanical - <c>End(Instance, events)</c> becomes an
/// <c>Execute</c> taking an <c>IInstanceDataMutator</c>, returning <c>HandlerResult</c>, and required to be idempotent -
/// so this only reports the usages a developer must port by hand, including the DI registrations.
/// </summary>
internal sealed class RemovedProcessEndInterfaceDetector
{
    private static readonly IReadOnlySet<string> _removedInterfaces = new HashSet<string>(StringComparer.Ordinal)
    {
        "IProcessEnd",
    };

    private readonly CSharpSourceScanner _scanner;

    public RemovedProcessEndInterfaceDetector(CSharpSourceScanner scanner)
    {
        _scanner = scanner;
    }

    public MigrationResult Detect()
    {
        var matches = _scanner.Files.SelectMany(file =>
            CSharpSyntaxQueries
                .TypesImplementing(file, _removedInterfaces)
                .Concat(CSharpSyntaxQueries.TypeReferences(file, _removedInterfaces))
        );

        return WarnOnlyDetector.Report(ApiAction.PortProcessEnd, matches);
    }
}
