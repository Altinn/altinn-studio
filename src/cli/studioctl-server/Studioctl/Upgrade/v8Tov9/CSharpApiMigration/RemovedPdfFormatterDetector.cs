namespace Altinn.Studio.Cli.Upgrade.v8Tov9.CSharpApiMigration;

/// <summary>
/// Warn-only detector for the removed <c>IPdfFormatter</c> and its default <c>NullPdfFormatter</c>. An
/// app that implements or registers the interface no longer compiles against v9, and the logic cannot
/// be translated automatically: the C# conditions have to become static <c>excludeFromPdf</c> lists or
/// a custom layout on a PDF service task, so this only reports the usages, including the DI
/// registrations, for the developer to port by hand.
/// </summary>
internal sealed class RemovedPdfFormatterDetector
{
    private static readonly IReadOnlySet<string> _removedTypes = new HashSet<string>(StringComparer.Ordinal)
    {
        "IPdfFormatter",
        "NullPdfFormatter",
    };

    private readonly CSharpSourceScanner _scanner;

    public RemovedPdfFormatterDetector(CSharpSourceScanner scanner)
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

        return WarnOnlyDetector.Report(ApiAction.ReplaceFormatter, matches);
    }
}
