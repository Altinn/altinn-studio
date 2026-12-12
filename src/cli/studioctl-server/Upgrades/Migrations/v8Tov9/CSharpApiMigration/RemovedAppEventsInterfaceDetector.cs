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
/// With a semantic model only Altinn's own types are reported, as in
/// <see cref="InternalizedServiceTypeDetector"/>. Without one the simple names are matched.
/// </remarks>
internal sealed class RemovedAppEventsInterfaceDetector
{
    private static readonly IReadOnlySet<string> _removedTypes = new HashSet<string>(StringComparer.Ordinal)
    {
        "IAppEvents",
        "DefaultAppEvents",
    };

    private readonly CSharpSourceScanner _scanner;

    public RemovedAppEventsInterfaceDetector(CSharpSourceScanner scanner)
    {
        _scanner = scanner;
    }

    public MigrationResult Detect()
    {
        var matches = _scanner.Files.SelectMany(static file =>
            file.SemanticModel is { } semanticModel
                ? CSharpSemanticQueries.AltinnTypeReferences(file, semanticModel, _removedTypes)
                : CSharpSyntaxQueries
                    .TypesImplementing(file, _removedTypes)
                    .Concat(CSharpSyntaxQueries.TypeReferences(file, _removedTypes))
        );

        return WarnOnlyDetector.Report(ApiAction.PortAppEvents, matches);
    }
}
