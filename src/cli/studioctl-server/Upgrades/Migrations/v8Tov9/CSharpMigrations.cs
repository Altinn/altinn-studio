using System.Globalization;
using System.Text.RegularExpressions;
using Altinn.Studio.Cli.Upgrade.ProjectFile;
using Altinn.Studio.Cli.Upgrade.v8Tov9.CSharpApiMigration;
using Altinn.Studio.Cli.Upgrade.v8Tov9.KnownScenarios;
using Altinn.Studio.Common.Domain.App;
using Microsoft.CodeAnalysis;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

/// <summary>
/// The C# rules share a compilation and the latest syntax trees. Each rule returns one final
/// edit per affected document, even if it transformed several nodes in that document.
/// </summary>
internal sealed class CSharpMigrations
{
    private static readonly Regex _programCsPathMatcher = new(
        @"^Program\.cs$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant
    );

    private static readonly Regex _allCSharpFilesMatcher = new(
        @"\.cs$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant
    );

    // Namespace the IServiceTask interface moved from / to between v8 and v9.
    private const string ServiceTaskOldNamespace = "Altinn.App.Core.Internal.Process.ProcessTasks.ServiceTasks";
    private const string ServiceTaskNewNamespace = "Altinn.App.Core.Features.Process";

    /// <summary>
    /// The eFormidling client moved out of the Altinn.Common.EFormidlingClient package and into
    /// Altinn.App.Core in v9. Matching is on the exact namespace, so the entries below are the whole
    /// mapping - notably <c>Altinn.EFormidlingClient.Extensions</c> is deliberately absent, having no
    /// destination; <see cref="CSharpApiMigration.RemovedEFormidlingClientApiDetector"/> reports it
    /// instead.
    /// </summary>
    internal static readonly (string Old, string New)[] EFormidlingNamespaces =
    [
        ("Altinn.Common.EFormidlingClient", "Altinn.App.Core.EFormidling.Interface"),
        ("Altinn.Common.EFormidlingClient.Configuration", "Altinn.App.Core.EFormidling.Configuration"),
        ("Altinn.Common.EFormidlingClient.Models", "Altinn.App.Core.EFormidling.Models"),
        ("Altinn.Common.EFormidlingClient.Models.SBD", "Altinn.App.Core.EFormidling.Models.SBD"),
    ];

    // A public v8 type removed in v9. Resolving it proves both that the compilation has real
    // references and that those references are the v8 surface.
    private const string V8ProbeTypeMetadataName = "Altinn.App.Core.Features.IProcessTaskEnd";

    private readonly string projectFile;
    private readonly CSharpSourceScanner scanner;

    internal CSharpMigrations(UpgradeApp app)
        : this(app.ProjectFile, app.CSharp.SourceCompilation) { }

    internal CSharpMigrations(string projectFile, Compilation? compilation)
    {
        this.projectFile = projectFile;
        scanner = CSharpSourceScanner.ForProject(projectFile, compilation);
    }

    /// <summary>
    /// Decides whether a hydrated compilation is usable for exact v8 symbol detection.
    /// Returns null when usable, or an actionable reason to fall back to syntax-based detection.
    /// </summary>
    internal static string? ValidateV8Source(
        Compilation? compilation,
        IReadOnlyList<string> loadFailures,
        string? restoreError,
        CancellationToken cancellationToken
    )
    {
        if (compilation is null)
            return "the project produced no compilation";

        if (compilation.GetTypeByMetadataName(V8ProbeTypeMetadataName) is null)
        {
            var cause = loadFailures.Count > 0 ? loadFailures[0] : restoreError;
            return "the compilation does not resolve the Altinn.App v8 API ("
                + (cause ?? "is the app on v8 packages, and is the SDK the app targets installed?")
                + ")";
        }

        var errors = compilation
            .GetDiagnostics(cancellationToken)
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
            .ToList();
        if (errors.Count > 0)
        {
            var first = errors[0];
            return $"the app does not compile before the upgrade ({errors.Count} error(s), first: {first.Id} "
                + $"{first.GetMessage(CultureInfo.InvariantCulture)}); "
                + "fix the build or proceed with syntax-based detection";
        }

        return null;
    }

    /// <summary>
    /// Decides whether an upgraded target compilation resolves the v9 API and complete references.
    /// Unrelated source errors from a partial upgrade are permitted.
    /// </summary>
    internal static string? ValidateV9Target(
        Compilation? compilation,
        string? restoreError,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (restoreError is not null)
            return restoreError;
        if (compilation is null)
            return "the target project produced no compilation";

        var cancellationTokenType = compilation.GetTypeByMetadataName("System.Threading.CancellationToken");
        if (
            compilation.GetSpecialType(SpecialType.System_Object).TypeKind == TypeKind.Error
            || cancellationTokenType is null
        )
            return "the target framework references are unavailable";

        // Assembly versions are not reliable for source ProjectReferences. This signature changed in
        // v9 and proves the actual target surface, whereas the Correspondence type also exists in v8.
        var calculator = compilation.GetTypeByMetadataName("Altinn.App.Core.Features.Payment.IOrderDetailsCalculator");
        if (
            !CSharpSemanticQueries.IsAltinnAppSymbol(calculator)
            || calculator
                ?.GetMembers("CalculateOrderDetails")
                .OfType<IMethodSymbol>()
                .Any(method =>
                    method.Parameters.Length == 3
                    && SymbolEqualityComparer.Default.Equals(method.Parameters[2].Type, cancellationTokenType)
                ) != true
        )
            return "the compilation does not resolve the Altinn.App v9 API";

        // Source errors can be useful TODOs after migration. Missing framework/assembly references
        // are different: they make name lookup incomplete even when the v9 probe happens to resolve.
        var referenceError = compilation
            .GetDiagnostics(cancellationToken)
            .FirstOrDefault(diagnostic =>
                diagnostic.Severity == DiagnosticSeverity.Error
                && diagnostic.Id is "CS0006" or "CS0012" or "CS0518" or "CS1069" or "CS1070" or "CS1705" or "CS7069"
            );
        return referenceError is null
            ? null
            : $"the target references are incomplete ({referenceError.Id}: "
                + $"{referenceError.GetMessage(CultureInfo.InvariantCulture)})";
    }

    public CSharpSourceScanner Scanner => scanner;

    private Migration Rule(string id, string name, string cleanMessage, Func<MigrationContext, MigrationResult> run) =>
        Migration.Define(id, name, context => scanner.Complete(run(context)), cleanMessage);

    internal Migration CheckEncoding() =>
        Migration.Define(
            "csharp.encoding",
            "C# source files",
            _ =>
            {
                var skipped = scanner.UnsupportedEncoding;
                if (skipped.Count == 0)
                {
                    var legacy = scanner.Files.Where(f => !f.IsUtf8).ToArray();
                    if (legacy.Length == 0)
                        return new MigrationResult();
                    var finding = UpgradeFinding.Info(
                        "csharp.asciiEdits",
                        $"Limited C# edits to ASCII in {legacy.Length} file(s) with a legacy encoding.",
                        [.. legacy.Select(f => UpgradeEvidence.InApp(f.RelativePath, 0, ""))]
                    );
                    return new MigrationResult(findings: [finding]);
                }

                var evidence = skipped.Select(path => UpgradeEvidence.InApp(path, 0, "")).ToArray();
                return new MigrationResult(
                    findings:
                    [
                        UpgradeFinding.Manual(
                            "v9.csharp.encoding",
                            "Save the listed files as UTF-8 and rerun the upgrade. Their C# rewrites and API checks were skipped. Files: "
                                + string.Join(", ", evidence.Select(e => AppPaths.ProjectRelative(e.Path))),
                            evidence
                        ),
                    ]
                );
            },
            cleanMessage: "All C# sources use UTF-8"
        ) with
        {
            OmitWhenEmpty = true,
        };

    public IEnumerable<Migration> BeforeRestore()
    {
        yield return CheckEncoding();
        yield return Rule(
            "csharp.removeUnusedPdfFormatters",
            "Unused IPdfFormatter",
            "No IPdfFormatter implementations that can be removed safely",
            _ => new UnusedPdfFormatterMigration(scanner).Migrate()
        );
        yield return Rule(
            "csharp.knownScenarios",
            "Known scenarios",
            "No code matches a known scenario",
            _ =>
                scanner.HasSemanticModels
                    ? new KnownScenarioMigration(scanner).Migrate()
                    : new MigrationResult(
                        findings:
                        [
                            UpgradeFinding.Skip(
                                "csharp.rewrite.scenariosNotChecked",
                                "Not checked without the app's v8 compilation"
                            ),
                        ]
                    )
        );
        yield return Rule(
            "csharp.openApiNamespace",
            "OpenAPI namespace",
            "No changes",
            _ =>
            {
                var builder = new MigrationResultBuilder();
                var migration = new UsingNamespaceMigration(scanner, builder);
                migration.Migrate("Microsoft.OpenApi.Models", "Microsoft.OpenApi", _programCsPathMatcher);
                return builder.Build();
            }
        );
    }

    public IEnumerable<Migration> AfterRestore()
    {
        yield return Rule(
            "csharp.serviceTaskNamespace",
            "IServiceTask namespace",
            "No changes",
            _ =>
            {
                var builder = new MigrationResultBuilder();
                var migration = new UsingNamespaceMigration(scanner, builder);
                migration.Migrate(ServiceTaskOldNamespace, ServiceTaskNewNamespace, _allCSharpFilesMatcher);
                return builder.Build();
            }
        );
        yield return Rule(
            "csharp.eFormidlingHookSignatures",
            "eFormidling metadata and receivers",
            $"No {string.Join(" or ", EFormidlingHookSignatureMigration.InterfaceNames)} implementations to update",
            context =>
            {
                var migration = new EFormidlingHookSignatureMigration(
                    scanner,
                    EFormidlingHookSignatureMigration.ProjectEnablesNullableAnnotations(projectFile)
                );
                return migration.Migrate(context.CancellationToken);
            }
        );
        yield return Rule(
            "csharp.eFormidlingClientNamespaces",
            "eFormidling client namespaces",
            "No changes",
            _ =>
            {
                var builder = new MigrationResultBuilder();
                var migration = new UsingNamespaceMigration(scanner, builder);
                foreach (var (oldNamespace, newNamespace) in EFormidlingNamespaces)
                {
                    migration.Migrate(oldNamespace, newNamespace, _allCSharpFilesMatcher);
                }

                return builder.Build();
            }
        );
        yield return Rule(
            "csharp.eFormidlingRegistration",
            "eFormidling registration",
            "No v8 eFormidling registration in use",
            _ => new EFormidlingRegistrationMigration(scanner).Migrate()
        );
        yield return Rule(
            "csharp.cancellationTokenParameters",
            "CancellationToken parameters",
            $"No {string.Join(" or ", CancellationTokenParameterMigration.InterfaceNames)} implementations to update",
            context => new CancellationTokenParameterMigration(scanner).Migrate(context.CancellationToken)
        );
        yield return Rule(
            "csharp.correspondenceApis",
            "Correspondence APIs",
            "No removed Correspondence APIs in use",
            context => new CorrespondenceApiMigration(scanner).Migrate(context.CancellationToken)
        );
        yield return Rule(
            "csharp.platformHttpExceptionApis",
            "PlatformHttpException APIs",
            "No changed PlatformHttpException APIs in use",
            _ => new PlatformHttpExceptionApiMigration(scanner).Migrate()
        );
        yield return Rule(
            "csharp.notificationClients",
            "Notification clients",
            "No obsolete email or SMS notification clients in use",
            _ => new NotificationClientMigration(scanner).Migrate()
        );
        yield return Rule(
            "csharp.exclusiveGatewaySignature",
            "IProcessExclusiveGateway signature",
            "No IProcessExclusiveGateway implementations to update",
            context => new ExclusiveGatewaySignatureMigration(scanner).Migrate(context.CancellationToken)
        );
        yield return Rule(
            "csharp.previewPipelines",
            "Pipelines from an earlier v9 preview",
            "No pipelines from an earlier v9 preview to update",
            context => new PreviewPipelineMigration(scanner).Migrate(context.CancellationToken)
        );
        yield return Rule(
            "csharp.processTaskLifecycle",
            "IProcessTask lifecycle stages",
            "No IProcessTask lifecycle members to update",
            context => new ProcessTaskLifecycleMigration(scanner).Migrate(context.CancellationToken)
        );
        yield return Rule(
            "csharp.asyncSuffixApis",
            "Async suffix",
            "No renamed Async SDK methods in use",
            _ => new AsyncSuffixApiMigration(scanner).Migrate()
        );
        yield return Rule(
            "csharp.misspelledApis",
            "Misspelled APIs",
            "No renamed SDK API spellings in use",
            _ => new MisspelledApiMigration(scanner).Migrate()
        );
        yield return Rule(
            "csharp.fileAnalysisNamespace",
            "FileAnalysis namespace",
            "No changes",
            _ =>
            {
                var builder = new MigrationResultBuilder();
                var migration = new UsingNamespaceMigration(scanner, builder);
                migration.Migrate(
                    "Altinn.App.Core.Features.FileAnalyzis",
                    "Altinn.App.Core.Features.FileAnalysis",
                    _allCSharpFilesMatcher
                );
                return builder.Build();
            }
        );
        yield return Rule(
            "csharp.textService",
            "IText/TextClient",
            "No IText/TextClient usages to migrate",
            _ => new TextServiceMigration(scanner).Migrate()
        );
        yield return Rule(
            "csharp.appMetadataProperties",
            "IAppMetadata properties",
            "No IAppMetadata method calls in use",
            _ => new AppMetadataPropertyMigration(scanner).Migrate()
        );
        yield return Rule(
            "csharp.appResourcesParameterNames",
            "IAppResources parameter names",
            "No IAppResources calls pass the model parameter by its old name",
            _ => new AppResourcesParameterNameMigration(scanner).Migrate()
        );
        yield return Rule(
            "csharp.removeRedundantUsingDirectives",
            "Redundant using directives",
            "No changes",
            _ => RedundantUsingDirectiveMigration.Run(scanner, ProjectGlobalUsings.Read(projectFile))
        );
        yield return RemovedApiCheck();
    }

    // The detector also works against untouched source when package selection failed.
    internal Migration RemovedApiCheck() =>
        Migration.CheckSource(
            "csharp.removedApis",
            "Removed v9 C# APIs",
            _ => RemovedApis(scanner, projectFile),
            "No removed or changed v9 C# APIs in use"
        );

    internal static MigrationResult RemovedApis(CSharpSourceScanner scanner, string projectFile)
    {
        // The semantic-aware detectors bind against the pristine pre-rewrite view - the v8
        // compilation cannot bind names the rewriters already moved toward v9. The syntax-only
        // detectors read the live (rewritten) view, preserving their contract with the rewriters:
        // a usage is either fixed there or reported here, never both.
        var pristineView = scanner.PristineView;

        return WarnOnlyDetector.Combine(
            new RemovedTaskEventInterfaceDetector(scanner).Detect(),
            new RemovedProcessEndInterfaceDetector(scanner).Detect(),
            new RemovedAppEventsInterfaceDetector(pristineView).Detect(),
            new RemovedPdfFormatterDetector(scanner).Detect(),
            new RemovedEventsReceiveStackDetector(scanner).Detect(),
            new ServiceTaskResultApiDetector(pristineView).Detect(),
            new LegacyEFormidlingCodeDetector(pristineView).Detect(),
            new RemovedEFormidlingClientApiDetector(scanner).Detect(),
            new RemovedInternalProcessTypeDetector(scanner).Detect(),
            new LegacyCorrespondenceCodeDetector(scanner).Detect(),
            new PlatformHttpExceptionApiDetector(scanner).Detect(),
            new RemovedMaskinportenShimDetector(scanner).Detect(),
            new ExternalMaskinportenPackageDetector(scanner, projectFile).Detect(),
            new MaskinportenClientOverrideDetector(scanner).Detect(),
            new RemovedAppResourcesApiDetector(pristineView).Detect(),
            new InternalizedServiceTypeDetector(
                pristineView,
                ProjectGlobalUsings.Read(projectFile),
                liveView: scanner
            ).Detect(),
            new RemovedFeatureManagementDetector(scanner).Detect(),
            new RemovedAppSettingsMemberDetector(pristineView).Detect(),
            new InternalizedAppTypeDetector(pristineView).Detect()
        );
    }

    internal async Task<MigrationResult> ValidationTextKeys(string projectFolder, CancellationToken token = default)
    {
        var textIds = await AppTextResources.ReadIds(projectFolder, token);
        var renamedTextIds = TextResourceKeyMigration.KeyRenames.ToDictionary(
            rename => rename.Old,
            rename => rename.New,
            StringComparer.Ordinal
        );
        var initializers = textIds is null
            ? new MigrationResult(
                findings:
                [
                    UpgradeFinding.Skip(
                        "texts.incompleteCatalog",
                        "Skipped validation text key lookups because some app texts could not be read."
                    ),
                ]
            )
            : new ValidationDescriptionTextKeyMigration(scanner, textIds, renamedTextIds).Migrate();
        var calls = new CreateValidationIssueDescriptionMigration(scanner).Migrate();
        return scanner.Complete(new MigrationResult(findings: [.. initializers.Findings, .. calls.Findings]));
    }
}
