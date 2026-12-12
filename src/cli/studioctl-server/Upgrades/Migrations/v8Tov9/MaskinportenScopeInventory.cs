using System.Xml.Linq;
using Altinn.Studio.Cli.Upgrade.v8Tov9.CSharpApiMigration;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

internal enum ScopeUse
{
    Explicit,
    Fiks,
    Correspondence,
}

internal abstract record ScopeOrigin(UpgradeEvidence Evidence)
{
    internal sealed record Code(CSharpSite Site, ScopeUse Use) : ScopeOrigin(Site.Location.Evidence(Site.Symbol));

    internal sealed record Setting(MaskinportenSection Section)
        : ScopeOrigin(UpgradeEvidence.File(Section.Path, symbol: "Scope"));

    internal sealed record FiksTask(string? TaskId) : ScopeOrigin(ProcessEvidence.Task(TaskId, "fiksArkiv"));
}

internal sealed record MaskinportenScope(string Name, ValueList<ScopeOrigin> Origins);

internal sealed record MaskinportenScopes(ValueList<MaskinportenScope> Items) : UpgradeDetail;

/// <summary>
/// <para>The Maskinporten scopes an app appears to need, gathered from everything the upgrade can see and
/// reported as one list with the evidence for each.</para>
/// <para>It exists because Maskinporten grants scopes per client registration, and a local run does not use the
/// registration a deployed app uses. The app itself has one Maskinporten identity and never configures its own
/// credentials - it reads whatever the platform provisions - but studioctl cannot yet provision the credentials
/// Studio issues, so a developer testing against a real external API supplies a client for it to provision
/// instead. That is a gap in the local harness rather than a second identity, and its practical cost is that
/// the same scopes have to be selected in Studio and present on the supplied client. One list serves both.</para>
/// <para>The list is deliberately not exhaustive, and says so: a scope passed as a variable, a constant or a
/// configuration read is invisible to a syntax-only scan, and a direct
/// <c>IMaskinportenClient.GetAccessToken(..)</c> call is not harvested at all because <c>GetAccessToken</c>
/// is too generic a name to match without a semantic model. Reporting a short honest list beats implying a
/// complete one.</para>
/// <para><c>altinn:serviceowner</c> and its <c>instances.read</c>/<c>instances.write</c> children are
/// deliberately never reported. Studio adds them to the provisioned client automatically when a v9 app is
/// built, and a local run does not need them, so listing them would be three rows of noise on every app to
/// serve the rare case of an app minting an organization token against a real environment.</para>
/// </summary>
internal static class MaskinportenScopeInventory
{
    /// <summary>
    /// The scope Fiks requires. It is fixed in practice: <c>KS.Fiks.IO.Send.Client</c> and the Fiks
    /// Maskinporten client document it as the scope for every Fiks integration, and it appears nowhere in
    /// this repository because the app libraries forward whatever scopes they are handed.
    /// </summary>
    private const string FiksScope = "ks:fiks";

    /// <summary>
    /// The scope the correspondence client requires, from <c>ICorrespondenceClient</c>'s own contract. That
    /// contract also names <c>altinn:serviceowner</c>, which is deliberately not reported here.
    /// </summary>
    private const string CorrespondenceScope = "altinn:correspondence.write";

    /// <summary>
    /// Registration and client names that say an app uses Fiks. Either the setup call or a
    /// <c>fiksArkiv</c> service task in the process is enough.
    /// </summary>
    private static readonly IReadOnlySet<string> _fiksMethods = new HashSet<string>(StringComparer.Ordinal)
    {
        "AddFiksArkiv",
        "AddFiksIOClient",
    };

    private static readonly IReadOnlySet<string> _correspondenceTypes = new HashSet<string>(StringComparer.Ordinal)
    {
        "ICorrespondenceClient",
    };

    /// <summary>
    /// The scope-taking authorization helpers. Only these two names are matched: both are unambiguously
    /// Maskinporten's, so every string literal handed to one is a scope.
    /// </summary>
    private static readonly IReadOnlySet<string> _scopeMethods = new HashSet<string>(StringComparer.Ordinal)
    {
        "UseMaskinportenAuthorization",
        "UseMaskinportenAltinnAuthorization",
    };

    private static readonly IReadOnlySet<string> _tokenRequestTypes = new HashSet<string>(StringComparer.Ordinal)
    {
        "MaskinportenTokenRequest",
    };

    private static readonly XNamespace _bpmnNs = "http://www.omg.org/spec/BPMN/20100524/MODEL";
    private static readonly XNamespace _altinnNs = "http://altinn.no/process";

    public static MigrationResult Inspect(CSharpSourceScanner scanner, string projectFolder)
    {
        var boundSections = new MaskinportenClientOverrideDetector(scanner).NamedSections();
        var settings = new MaskinportenSettingsSectionDetector(projectFolder, boundSections).Detect();
        var inventory = Collect(scanner, projectFolder, settings.Scopes);
        return new MigrationResult(findings: inventory is null ? settings.Findings : [.. settings.Findings, inventory]);
    }

    private static UpgradeFinding? Collect(
        CSharpSourceScanner scanner,
        string projectFolder,
        ValueList<ConfiguredScope> configured
    )
    {
        var found = new SortedDictionary<string, List<ScopeOrigin>>(StringComparer.Ordinal);

        void Add(string scope, ScopeOrigin origin)
        {
            var trimmed = scope.Trim();
            if (trimmed.Length == 0 || IsServiceOwnerScope(trimmed))
                return;
            if (!found.TryGetValue(trimmed, out var origins))
            {
                origins = [];
                found[trimmed] = origins;
            }
            origins.Add(origin);
        }

        foreach (var file in scanner.Files)
        {
            foreach (var (match, value) in CSharpSyntaxQueries.StringArgumentsOf(file, _scopeMethods))
                Add(value, Origin(match, ScopeUse.Explicit));

            foreach (
                var (match, value) in CSharpSyntaxQueries.InitializerStringValues(file, _tokenRequestTypes, "Scopes")
            )
                Add(value, Origin(match, ScopeUse.Explicit));

            foreach (var match in CSharpSyntaxQueries.InvokedMethods(file, _fiksMethods))
                Add(FiksScope, Origin(match, ScopeUse.Fiks));

            foreach (var match in CSharpSyntaxQueries.TypeReferences(file, _correspondenceTypes))
                Add(CorrespondenceScope, Origin(match, ScopeUse.Correspondence));
        }

        foreach (var task in FiksTasks(projectFolder))
            Add(FiksScope, task);

        foreach (var scope in configured)
            Add(scope.Name, new ScopeOrigin.Setting(scope.Section));

        if (found.Count == 0)
            return UnresolvedRequests(scanner);

        var scopes = new MaskinportenScopes([
            .. found.Select(entry => new MaskinportenScope(entry.Key, [.. entry.Value.Distinct()])),
        ]);
        return UpgradeFinding.Review(
            "maskinporten.reviewScopes",
            scopes,
            evidence: [.. scopes.Items.SelectMany(scope => scope.Origins).Select(origin => origin.Evidence).Distinct()]
        );
    }

    private static ScopeOrigin.Code Origin(CSharpApiMatch match, ScopeUse use) =>
        new(new CSharpSite(match.Site, match.Symbol), use);

    // Silence would imply that no scopes are needed. Give the developer each call site to inspect,
    // even when the scopes come exclusively from variables, constants or configuration.
    private static UpgradeFinding? UnresolvedRequests(CSharpSourceScanner scanner)
    {
        var requests = scanner
            .Files.SelectMany(file =>
                CSharpSyntaxQueries
                    .InvokedMethods(file, _scopeMethods)
                    .Concat(CSharpSyntaxQueries.TypeReferences(file, _tokenRequestTypes))
            )
            .Select(match => new CSharpSite(match.Site, match.Symbol))
            .Distinct()
            .ToArray();
        return requests.Length > 0 ? CSharpSites.Manual("maskinporten.identifyScopes", requests) : null;
    }

    // An unreadable process is no evidence. A C# registration may still establish Fiks use.
    private static IEnumerable<ScopeOrigin.FiksTask> FiksTasks(string projectFolder)
    {
        var processFile = AppFiles.Find(projectFolder, AppPaths.Process);
        if (processFile is null)
            return [];

        XDocument document;
        try
        {
            document = XDocument.Load(processFile);
        }
        catch (Exception exception)
            when (exception is System.Xml.XmlException or IOException or UnauthorizedAccessException)
        {
            return [];
        }

        return document
            .Descendants(_bpmnNs + "serviceTask")
            .Where(task =>
                task.Descendants(_altinnNs + "taskType")
                    .Any(type => string.Equals(type.Value.Trim(), "fiksArkiv", StringComparison.Ordinal))
            )
            .Select(task => new ScopeOrigin.FiksTask(task.Attribute("id")?.Value));
    }

    /// <summary>
    /// Whether a scope is <c>altinn:serviceowner</c> or one of its children, which are never reported.
    /// Matched on the segment boundary so that a differently-named scope merely starting with the same
    /// letters is still reported.
    /// </summary>
    private static bool IsServiceOwnerScope(string scope) =>
        string.Equals(scope, "altinn:serviceowner", StringComparison.OrdinalIgnoreCase)
        || scope.StartsWith("altinn:serviceowner/", StringComparison.OrdinalIgnoreCase);
}
