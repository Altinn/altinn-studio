using Altinn.Studio.Cli.UpgradeV2.Forms;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>
/// Reports obsolete Maskinporten configuration sections that v9 never reads and lists the Maskinporten scopes the app
/// appears to need from its code, settings and process. Changes nothing.
/// </summary>
/// <remarks>
/// <para>
/// A v9 app has one Maskinporten identity, provisioned by Altinn Studio outside the app's configuration. Sections that
/// v8 bound to the built-in client (the default <c>MaskinportenSettings</c> unless shaped for the external
/// <c>Altinn.ApiClients.Maskinporten</c> package, plus any section named in <c>ConfigureMaskinportenClient</c> or
/// <c>WithMaskinportenConfig</c>) and unbound objects carrying built-in-only keys are reported as warnings so the
/// developer can remove them after saving any local-run client via <c>studioctl app maskinporten set</c>.
/// </para>
/// <para>
/// <see cref="RemovedMaskinportenApis"/> owns the removed C# API call sites (including
/// <c>ConfigureMaskinportenClient</c> and <c>WithMaskinportenConfig</c>). This check reads those calls only to find
/// which configuration sections were bound, and reports the configuration sections and needed scopes.
/// </para>
/// </remarks>
internal sealed class MaskinportenSettingsSection : IMigration
{
    private const string FiksScope = "ks:fiks";
    private const string CorrespondenceScope = "altinn:correspondence.write";
    private const string FiksArkivTaskType = "fiksArkiv";

    private const string BoundSummary =
        "This app fed the built-in Maskinporten client from these configuration sections, which v9 never reads. "
        + "An app has one Maskinporten identity, the client Studio provisions for it, and the app libraries read "
        + "those credentials from the provisioned settings file rather than from the app's configuration. Delete "
        + "the sections; if one holds a private key, that key is worth removing from the repository on its own "
        + "merits. If one holds the client you use for local runs, paste the section into studioctl app "
        + "maskinporten set first, and studioctl provisions the client to the app for local runs the way Studio "
        + "does when the app is deployed. One exception: a default MaskinportenSettings section that configures "
        + "the external Altinn.ApiClients.Maskinporten package, with its Environment and key kept in user "
        + "secrets or a key vault, is still read by that package - keep it. Whatever you do with the section, "
        + "the scopes it names still have to be in place - selected in Studio for the deployed app, and on the "
        + "client you supply for local runs. The scope list below has them, taken from these sections before "
        + "they go. Sections found:";

    private const string LeftoverSummary =
        "These configuration objects look like credentials for the built-in Maskinporten client - they carry "
        + "the keys its settings had - but nothing in the app binds them, and v9 reads nothing there either. "
        + "Most likely leftovers: delete them, and if one is the client you use for local runs, paste it into "
        + "studioctl app maskinporten set first. (An object configuring the external "
        + "Altinn.ApiClients.Maskinporten package is still read by that package and is not reported.) Any "
        + "scopes they name are in the scope list below, which is where to check them before deleting. "
        + "Objects found:";

    private const string ScopesSummary =
        "Maskinporten scopes this app appears to need. The app has one Maskinporten identity and reads whatever "
        + "the platform provisions for it, but Maskinporten grants scopes per client registration, and a local "
        + "run cannot use the credentials Studio provisions - so these scopes have to be in place in two spots. "
        + "For the deployed app, select them in Studio under App settings, \"Velg scopes fra Maskinporten\" - "
        + "that needs an Ansattporten sign-in on behalf of the organization that owns the app, and takes effect "
        + "the next time the app is built and deployed, so do it before you deploy. For local runs, the client "
        + "you supply with studioctl app maskinporten set must already have them in Maskinporten. Scopes found:";

    private const string UnreadableScopes =
        "This app requests Maskinporten tokens, but none of the scopes it asks for are written as literals - "
        + "they come from variables, constants or configuration - so the upgrade cannot list them. Work them "
        + "out from the call sites yourself. They are still needed in both spots: select them in Studio under "
        + "App settings, \"Velg scopes fra Maskinporten\", for the deployed app, and make sure the client you "
        + "supply with studioctl app maskinporten set has them for local runs.";

    private const string IncompleteScopes =
        "This list covers the scopes named as literals in your code, configuration and process. A scope "
        + "passed as a variable or read from configuration, or one requested through a direct "
        + "IMaskinportenClient.GetAccessToken(..) call, is not listed - check those call sites yourself. The "
        + "altinn:serviceowner scopes are not listed either: Studio adds them to the provisioned client "
        + "automatically when a v9 app is built.";

    private static readonly IReadOnlySet<string> _overrideMethods = ApiUses.Names(
        "ConfigureMaskinportenClient",
        "WithMaskinportenConfig"
    );
    private static readonly IReadOnlySet<string> _scopeMethods = ApiUses.Names(
        "UseMaskinportenAuthorization",
        "UseMaskinportenAltinnAuthorization"
    );
    private static readonly IReadOnlySet<string> _tokenRequestTypes = ApiUses.Names("MaskinportenTokenRequest");
    private static readonly IReadOnlySet<string> _fiksMethods = ApiUses.Names("AddFiksArkiv", "AddFiksIOClient");
    private static readonly IReadOnlySet<string> _correspondenceTypes = ApiUses.Names("ICorrespondenceClient");

    private static readonly string[] _builtInOnlyKeys = ["jwk", "jwkBase64"];
    private static readonly string[] _externalOnlyKeys =
    [
        "Environment",
        "EncodedJwk",
        "EncodedX509",
        "CertificatePkcs12Path",
        "CertificatePkcs12Password",
        "CertificateStoreThumbprint",
        "ExhangeToAltinnToken",
        "Scope",
        "ConsumerOrgNo",
        "EnterpriseUserName",
        "EnterpriseUserPassword",
        "EnableDebugLogging",
        "ClientKey",
    ];

    public string Id => "app.maskinportenSettingsSection";
    public string Name => "Maskinporten settings and scopes";
    public string CleanMessage => "No obsolete MaskinportenSettings configuration and no Maskinporten scopes found";

    public void Define(MigrationBuilder migration)
    {
        var code = migration.Reads(V8Code.Files);
        var process = migration.Reads(FormsAppFiles.Process);
        var settings = migration.ReadsSource(FormsAppFiles.AllAppSettings);
        migration.Runs(run =>
        {
            var codeFiles = run.Read(code).OrderBy(file => file.Path.Value, StringComparer.Ordinal).ToList();
            var boundSections = NamedBoundSections(codeFiles);
            var settingsFiles = run.Read(settings)
                .Where(file => !IsIgnoredSettingsPath(file.Path))
                .OrderBy(file => file.Path.Value, StringComparer.Ordinal)
                .ToList();

            var (bound, leftovers, configuredScopes) = InspectSettings(settingsFiles, boundSections);
            ReportSections(run, "maskinporten.boundSections", BoundSummary, bound);
            ReportSections(run, "maskinporten.unboundSections", LeftoverSummary, leftovers);

            ReportScopes(run, codeFiles, run.Read(process), configuredScopes);
        });
    }

    private static HashSet<string> NamedBoundSections(IReadOnlyList<CSharpSource> codeFiles)
    {
        var sections = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { V8Settings.MaskinportenSection };
        foreach (var file in codeFiles)
        {
            foreach (var section in FirstStringArguments(file.Root, _overrideMethods))
                sections.Add(section);
        }
        return sections;
    }

    private static (
        List<(AppPath Path, string Key)> Bound,
        List<(AppPath Path, string Key)> Leftovers,
        List<(string Name, AppPath Path, string Key)> Scopes
    ) InspectSettings(IReadOnlyList<ReadFile<AppSettingsDocument>> settingsFiles, IReadOnlySet<string> boundSections)
    {
        var bound = new List<(AppPath Path, string Key)>();
        var leftovers = new List<(AppPath Path, string Key)>();
        var scopes = new List<(string Name, AppPath Path, string Key)>();
        var orderedBound = boundSections.Order(StringComparer.OrdinalIgnoreCase).ToList();

        foreach (var file in settingsFiles)
        {
            var parser = new AppSettingsParser(file.Document);
            var matched = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var name in orderedBound)
            {
                if (!parser.TryFindSection(name, out var section))
                    continue;

                matched.Add(section.Path);
                var isDefault = string.Equals(name, V8Settings.MaskinportenSection, StringComparison.OrdinalIgnoreCase);
                if (isDefault && IsExternalPackageObject(section))
                    continue;

                bound.Add((file.Path, section.Path));
            }

            foreach (var section in parser.Sections())
            {
                var isBound = matched.Contains(section.Path);
                if (
                    !isBound
                    && !IsUnderAny(section.Path, matched)
                    && LooksLikeBuiltInCredentials(section)
                    && !IsExternalPackageObject(section)
                )
                    leftovers.Add((file.Path, section.Path));

                if (
                    string.Equals(section.Path, V8Settings.MaskinportenSection, StringComparison.OrdinalIgnoreCase)
                    && IsExternalPackageObject(section)
                )
                    continue;

                if (!isBound && !IsMaskinportenShaped(section))
                    continue;

                if (parser.TryParseStrings(section, "Scope", out var rawScopes, out _) && rawScopes is not null)
                {
                    foreach (var raw in rawScopes)
                    {
                        foreach (var scope in SplitScopes(raw))
                            scopes.Add((scope, file.Path, section.Path));
                    }
                }
            }
        }

        return (bound, leftovers, scopes);
    }

    private static void ReportSections(
        MigrationRun run,
        string code,
        string summary,
        List<(AppPath Path, string Key)> sections
    )
    {
        if (sections.Count == 0)
            return;

        run.Report(
            Finding.Warning(code, summary, [.. sections.Select(section => new Evidence(section.Path)).Distinct()])
        );
        foreach (var (path, key) in sections)
            run.Report(Finding.Warning(code, $"{path.Value}: {key}", [new Evidence(path, Symbol: key)]));
    }

    private static void ReportScopes(
        MigrationRun run,
        IReadOnlyList<CSharpSource> codeFiles,
        ReadFile<FormsProcessDocument>? processFile,
        IReadOnlyList<(string Name, AppPath Path, string Key)> configuredScopes
    )
    {
        var found = new SortedDictionary<string, List<(string Source, Evidence Evidence)>>(StringComparer.Ordinal);

        void Add(string scope, string source, Evidence evidence)
        {
            var trimmed = scope.Trim();
            if (trimmed.Length == 0 || IsServiceOwnerScope(trimmed))
                return;
            if (!found.TryGetValue(trimmed, out var origins))
            {
                origins = [];
                found[trimmed] = origins;
            }
            origins.Add((source, evidence));
        }

        foreach (var file in codeFiles)
        {
            foreach (var (use, value) in StringArgumentsOf(file.Root, _scopeMethods))
                Add(value, CodeSource(file.Path, use, ""), CodeEvidence(file.Path, use));

            foreach (var (use, value) in InitializerStringValues(file.Root, _tokenRequestTypes, "Scopes"))
                Add(value, CodeSource(file.Path, use, ""), CodeEvidence(file.Path, use));

            foreach (var use in ApiUses.Calls(file.Root, _fiksMethods))
                Add(FiksScope, CodeSource(file.Path, use, "Fiks: "), CodeEvidence(file.Path, use));

            foreach (var use in ApiUses.TypeReferences(file.Root, _correspondenceTypes))
                Add(CorrespondenceScope, CodeSource(file.Path, use, "correspondence: "), CodeEvidence(file.Path, use));
        }

        if (processFile is not null)
        {
            var processParser = new V9ProcessParser(processFile.Document);
            foreach (var task in processFile.Document.Tasks)
            {
                if (
                    processParser.TryParse(task, out var parsed, out _)
                    && parsed.Element == ProcessTaskElement.ServiceTask
                    && string.Equals(parsed.TaskType, FiksArkivTaskType, StringComparison.Ordinal)
                )
                    Add(
                        FiksScope,
                        $"Fiks: a fiksArkiv service task in {AppPaths.ProjectRelative(AppPaths.Process)}",
                        new Evidence(processFile.Path, Symbol: parsed.Id)
                    );
            }
        }

        foreach (var scope in configuredScopes)
            Add(
                scope.Name,
                $"configured in {scope.Path.Value}: {scope.Key}",
                new Evidence(scope.Path, Symbol: "Scope")
            );

        if (found.Count == 0)
        {
            if (UnresolvedRequests(codeFiles) is { } unresolved)
                run.Report(unresolved);
            return;
        }

        run.Report(
            Finding.Warning(
                "maskinporten.reviewScopes",
                ScopesSummary,
                [.. found.Values.SelectMany(origins => origins).Select(origin => origin.Evidence).Distinct()]
            )
        );
        foreach (var (scopeName, origins) in found)
        {
            var sites = origins
                .Select(origin => origin.Source)
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal);
            run.Report(
                Finding.Warning(
                    "maskinporten.reviewScopes",
                    $"{scopeName} - {string.Join("; ", sites)}",
                    [.. origins.Select(origin => origin.Evidence).Distinct()]
                )
            );
        }
        run.Report(Finding.Warning("maskinporten.reviewScopes", IncompleteScopes));
    }

    private static Finding? UnresolvedRequests(IReadOnlyList<CSharpSource> codeFiles)
    {
        var evidence = codeFiles
            .SelectMany(file =>
                ApiUses
                    .Calls(file.Root, _scopeMethods)
                    .Concat(ApiUses.TypeReferences(file.Root, _tokenRequestTypes))
                    .Select(use => CodeEvidence(file.Path, use))
            )
            .Distinct()
            .ToArray();
        return evidence.Length > 0
            ? Finding.Manual("maskinporten.identifyScopes", UnreadableScopes, [.. evidence])
            : null;
    }

    private static bool LooksLikeBuiltInCredentials(AppSettingsSection section) =>
        HasAnyKey(section, _builtInOnlyKeys)
        || (section.HasKey("authority") && section.Path.Contains("maskinporten", StringComparison.OrdinalIgnoreCase));

    private static bool IsExternalPackageObject(AppSettingsSection section) =>
        HasAnyKey(section, _externalOnlyKeys) && !HasAnyKey(section, _builtInOnlyKeys);

    private static bool IsMaskinportenShaped(AppSettingsSection section) =>
        section.Path.Contains("maskinporten", StringComparison.OrdinalIgnoreCase)
        || (
            section.HasKey("clientId")
            && (HasAnyKey(section, _builtInOnlyKeys) || section.HasKey("EncodedJwk") || section.HasKey("EncodedX509"))
        );

    private static bool HasAnyKey(AppSettingsSection section, IReadOnlyList<string> keys)
    {
        foreach (var key in keys)
        {
            if (section.HasKey(key))
                return true;
        }
        return false;
    }

    private static bool IsUnderAny(string path, IEnumerable<string> parents) =>
        parents.Any(parent => path.StartsWith(parent + ":", StringComparison.OrdinalIgnoreCase));

    private static bool IsIgnoredSettingsPath(AppPath path) =>
        path
            .Value.Split('/')
            .Any(static segment =>
                segment.Equals("bin", StringComparison.OrdinalIgnoreCase)
                || segment.Equals("obj", StringComparison.OrdinalIgnoreCase)
                || segment.Equals("node_modules", StringComparison.OrdinalIgnoreCase)
                || segment.Equals(".git", StringComparison.Ordinal)
            );

    private static IEnumerable<string> SplitScopes(string value) =>
        value.Split([' ', ',', '\t'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static bool IsServiceOwnerScope(string scope) =>
        string.Equals(scope, "altinn:serviceowner", StringComparison.OrdinalIgnoreCase)
        || scope.StartsWith("altinn:serviceowner/", StringComparison.OrdinalIgnoreCase);

    private static int Line(SyntaxNode node) => node.GetLocation().GetLineSpan().StartLinePosition.Line + 1;

    private static string CodeSource(AppPath path, ApiUse use, string prefix) =>
        $"{prefix}{use.Symbol} at {path.Value}:{Line(use.At)}";

    private static Evidence CodeEvidence(AppPath path, ApiUse use) => new(path, Line(use.At), use.Symbol);

    private static IEnumerable<string> FirstStringArguments(
        CompilationUnitSyntax root,
        IReadOnlySet<string> methodNames
    )
    {
        foreach (var call in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            var method = ApiUses.Method(call);
            if (
                method is not null
                && methodNames.Contains(method.Identifier.Text)
                && call.ArgumentList.Arguments.FirstOrDefault()?.Expression
                    is LiteralExpressionSyntax { Token.Value: string value }
                && !string.IsNullOrWhiteSpace(value)
            )
                yield return value;
        }
    }

    private static IEnumerable<(ApiUse Use, string Value)> StringArgumentsOf(
        CompilationUnitSyntax root,
        IReadOnlySet<string> methodNames
    )
    {
        foreach (var call in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            var method = ApiUses.Method(call);
            if (method is null || !methodNames.Contains(method.Identifier.Text))
                continue;

            foreach (var argument in call.ArgumentList.Arguments)
            {
                if (argument.Expression is LiteralExpressionSyntax { Token.Value: string value })
                    yield return (new ApiUse(method, method.Identifier.Text), value);
            }
        }
    }

    private static IEnumerable<(ApiUse Use, string Value)> InitializerStringValues(
        CompilationUnitSyntax root,
        IReadOnlySet<string> typeNames,
        string memberName
    )
    {
        foreach (var creation in root.DescendantNodes().OfType<BaseObjectCreationExpressionSyntax>())
        {
            var typeName = ConstructedTypeName(creation);
            if (typeName is null || !typeNames.Contains(typeName) || creation.Initializer is null)
                continue;

            foreach (var expression in creation.Initializer.Expressions)
            {
                if (
                    expression is not AssignmentExpressionSyntax assignment
                    || assignment.Left is not IdentifierNameSyntax member
                    || member.Identifier.Text != memberName
                )
                    continue;

                foreach (var value in DirectStringElements(assignment.Right))
                    yield return (new ApiUse(assignment, $"{typeName}.{memberName}"), value);
            }
        }
    }

    private static IEnumerable<string> DirectStringElements(ExpressionSyntax expression)
    {
        if (expression is LiteralExpressionSyntax { Token.Value: string single })
            return [single];

        IEnumerable<ExpressionSyntax>? elements = expression switch
        {
            CollectionExpressionSyntax collection => collection
                .Elements.OfType<ExpressionElementSyntax>()
                .Select(static element => element.Expression),
            ArrayCreationExpressionSyntax { Initializer: { } initializer } => initializer.Expressions,
            ImplicitArrayCreationExpressionSyntax implicitArray => implicitArray.Initializer.Expressions,
            BaseObjectCreationExpressionSyntax { Initializer: { } initializer } => initializer.Expressions,
            _ => null,
        };

        return elements is null
            ? []
            : elements.OfType<LiteralExpressionSyntax>().Select(static literal => literal.Token.Value).OfType<string>();
    }

    private static string? ConstructedTypeName(BaseObjectCreationExpressionSyntax creation)
    {
        if (creation is ObjectCreationExpressionSyntax explicitCreation)
            return ApiUses.Simple(explicitCreation.Type);

        foreach (var node in creation.Ancestors())
        {
            switch (node)
            {
                case VariableDeclarationSyntax variable:
                    return ApiUses.Simple(variable.Type);
                case PropertyDeclarationSyntax property:
                    return ApiUses.Simple(property.Type);
                case ParameterSyntax parameter:
                    return ApiUses.Simple(parameter.Type);
                case AssignmentExpressionSyntax
                or ArgumentSyntax
                or ReturnStatementSyntax
                or ArrowExpressionClauseSyntax
                or InitializerExpressionSyntax:
                    return null;
            }
        }

        return null;
    }
}
