using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.CSharpApiMigration;

/// <summary>
/// Warn-only detector for the reworked <c>ServiceTaskResult</c> API on custom <c>IServiceTask</c>
/// implementations. The <c>IServiceTask</c> namespace move itself is auto-migrated (see the
/// <c>UsingNamespaceMigration</c> step); what cannot be auto-migrated is the result construction: the
/// v8 <c>ServiceTaskErrorHandling</c> record and <c>ServiceTaskErrorStrategy</c> enum are removed, and
/// the <c>Failed(...)</c>/<c>FailedAbortProcessNext()</c>/<c>FailedContinueProcessNext(...)</c>
/// factories are replaced by <c>FailedRetryable</c>/<c>FailedPermanent</c>/<c>EndTask</c>.
/// Choosing between retryable failure, permanent failure and success depends on the app's intent,
/// so this reports the call sites rather than transforming them.
/// </summary>
internal sealed class ServiceTaskResultApiDetector
{
    private static readonly IReadOnlySet<string> _removedTypes = new HashSet<string>(StringComparer.Ordinal)
    {
        "ServiceTaskErrorHandling",
        "ServiceTaskErrorStrategy",
        "ServiceTaskSuccessResult",
        "ServiceTaskFailedResult",
    };

    private static readonly IReadOnlySet<string> _removedFactories = new HashSet<string>(StringComparer.Ordinal)
    {
        "FailedAbortProcessNext",
        "FailedContinueProcessNext",
    };

    // `Failed` is too generic a name to match bare calls (unlike the distinctive factories above),
    // so the removed Failed(ServiceTaskErrorHandling) factory is only matched receiver-qualified.
    private static readonly IReadOnlySet<string> _removedQualifiedFactories = new HashSet<string>(
        StringComparer.Ordinal
    )
    {
        "Failed",
    };

    private const string ResultTypeName = "ServiceTaskResult";

    private const string Summary =
        "The ServiceTaskResult API changed in v9. The ServiceTaskErrorHandling record and "
        + "ServiceTaskErrorStrategy enum are removed, along with the ServiceTaskSuccessResult and "
        + "ServiceTaskFailedResult types (declare ServiceTaskResult instead) and the Failed(...)/"
        + "FailedAbortProcessNext()/FailedContinueProcessNext(...) factories. Rebuild the result using "
        + "ServiceTaskResult.FailedRetryable(message) (transient failure the engine should retry), "
        + "FailedPermanent(message) (give up), or EndTask(action) (succeed and advance the process). "
        + "For an external outcome that has not arrived yet, use a stage that returns Defer, or an ExternalStage. "
        + "Call sites found:";

    private readonly CSharpSourceScanner _scanner;
    private readonly CSharpSourceScanner? _liveView;

    /// <param name="scanner">The view to detect in: the pristine view, so that the v8 compilation binds the names.</param>
    /// <param name="liveView">
    /// The rewritten source, when it differs from <paramref name="scanner"/>. A match whose method or type name the
    /// rewritten file no longer has was ported by <see cref="ServiceTaskExecuteMigration"/>, and is not reported.
    /// </param>
    public ServiceTaskResultApiDetector(CSharpSourceScanner scanner, CSharpSourceScanner? liveView = null)
    {
        _scanner = scanner;
        _liveView = liveView;
    }

    public MigrationResult Detect()
    {
        var matches = _scanner.Files.SelectMany(file =>
            file.SemanticModel is { } semanticModel ? SemanticMatches(file, semanticModel) : SyntaxMatches(file)
        );

        if (_liveView is not null && !ReferenceEquals(_liveView, _scanner))
        {
            var pristine = _scanner.Files.ToDictionary(static file => file.RelativePath, StringComparer.Ordinal);
            var live = _liveView.Files.ToDictionary(static file => file.RelativePath, StringComparer.Ordinal);
            var occurrences = new Dictionary<(string, string), (List<int>, List<(int Line, bool Ported)>)>();
            matches = matches
                .Select(match =>
                    live.TryGetValue(match.RelativePath, out var liveFile)
                        ? InLiveFile(match, pristine[match.RelativePath], liveFile, occurrences)
                        : null
                )
                .OfType<CSharpApiMatch>()
                .ToList();
        }

        return WarnOnlyDetector.Report(Summary, matches);
    }

    /// <summary>
    /// The match at its line in the rewritten file, or null when the migration ported it. The name's occurrences are
    /// paired in order, which the rewrite keeps, counting each <c>FailedAbortProcessNext()</c> call the migration made
    /// a <c>FailedPermanent</c> call where it was. A match stands for every occurrence on its line, and is left out
    /// only when all of them were ported. When the rewrite changed their number, the match is kept at its line while
    /// the rewritten file still has the name.
    /// </summary>
    private static CSharpApiMatch? InLiveFile(
        CSharpApiMatch match,
        ScannedCSharpFile pristine,
        ScannedCSharpFile live,
        Dictionary<(string, string), (List<int>, List<(int Line, bool Ported)>)> occurrences
    )
    {
        var name = match.Symbol[(match.Symbol.LastIndexOf('.') + 1)..];
        if (!occurrences.TryGetValue((match.RelativePath, name), out var found))
        {
            found = (Lines(pristine, name), Occurrences(live, name));
            occurrences[(match.RelativePath, name)] = found;
        }

        var (pristineLines, liveNames) = found;
        if (pristineLines.Count != liveNames.Count || !pristineLines.Contains(match.Line))
            return liveNames.Any(static occurrence => !occurrence.Ported) ? match : null;

        var left = Enumerable
            .Range(0, pristineLines.Count)
            .Where(index => pristineLines[index] == match.Line && !liveNames[index].Ported)
            .Select(index => liveNames[index].Line)
            .ToList();
        return left.Count == 0 ? null : match with { Line = left[0] };
    }

    private static List<int> Lines(ScannedCSharpFile file, string name) =>
        file
            .Root.DescendantNodes()
            .OfType<SimpleNameSyntax>()
            .Where(node => node.Identifier.ValueText == name)
            .Select(file.GetLine)
            .ToList();

    /// <summary>The name's occurrences, and the calls the migration ported from it, in the order they are written.</summary>
    private static List<(int Line, bool Ported)> Occurrences(ScannedCSharpFile file, string name)
    {
        var portable = name == ServiceTaskExecuteMigration.AbortFactory;
        return file
            .Root.DescendantNodes()
            .Where(node =>
                node is SimpleNameSyntax simple
                    ? simple.Identifier.ValueText == name
                    : portable && node.HasAnnotation(ServiceTaskExecuteMigration.ConvertedAbortCall)
            )
            .Select(node => (file.GetLine(node), node is not SimpleNameSyntax))
            .ToList();
    }

    /// <summary>
    /// With the v8 compilation the removed factories bind to their symbols, so even <c>Failed</c> — too
    /// generic to match bare in syntax — is matched exactly, in whatever spelling (receiver-qualified,
    /// aliased, <c>using static</c>).
    /// </summary>
    private static IEnumerable<CSharpApiMatch> SemanticMatches(ScannedCSharpFile file, SemanticModel semanticModel) =>
        CSharpSemanticQueries
            .AltinnTypeReferences(file, semanticModel, _removedTypes)
            .Concat(CSharpSemanticQueries.InvokedAltinnMethods(file, semanticModel, _removedFactories))
            .Concat(
                CSharpSemanticQueries.InvokedAltinnMethods(
                    file,
                    semanticModel,
                    _removedQualifiedFactories,
                    containingTypeName: ResultTypeName
                )
            );

    private static IEnumerable<CSharpApiMatch> SyntaxMatches(ScannedCSharpFile file) =>
        CSharpSyntaxQueries
            .TypeReferences(file, _removedTypes)
            .Concat(CSharpSyntaxQueries.InvokedMethods(file, _removedFactories))
            .Concat(CSharpSyntaxQueries.InvokedMethodsOn(file, ResultTypeName, _removedQualifiedFactories));
}
