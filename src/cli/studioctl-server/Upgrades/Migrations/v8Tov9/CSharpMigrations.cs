using System.Text.RegularExpressions;
using Altinn.Studio.Cli.Upgrade.ProjectFile;
using Altinn.Studio.Cli.Upgrade.v8Tov9.CSharpApiMigration;
using Altinn.Studio.Cli.Upgrade.v8Tov9.KnownScenarios;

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

    private readonly Dictionary<string, DocumentEdit> _pending = new(StringComparer.Ordinal);
    private readonly string projectFile;
    private readonly CSharpSourceScanner scanner;

    internal CSharpMigrations(string projectFile, Microsoft.CodeAnalysis.Compilation? compilation)
    {
        this.projectFile = projectFile;
        scanner = CSharpSourceScanner.ForProject(projectFile, compilation, new CandidateWriter(Collect));
    }

    public CSharpSourceScanner Scanner => scanner;

    private void Collect(IReadOnlyList<DocumentEdit> edits)
    {
        foreach (var edit in edits)
        {
            // Several syntax passes within one rule can update the same tree. Each pass must
            // consume the previous proposal. Only the original and final bytes touch disk.
            if (_pending.TryGetValue(edit.Path, out var prior))
            {
                if (prior.Proposed is null || !prior.Proposed.AsSpan().SequenceEqual(edit.Expected))
                    throw new InvalidDataException($"Conflicting C# revisions for {edit.Path}.");
                _pending[edit.Path] = prior with { Proposed = edit.Proposed };
            }
            else
                _pending.Add(edit.Path, edit);
        }
    }

    private MigrationResult Finish(MigrationResult result)
    {
        if (_pending.Count == 0)
            return result;
        var edits = _pending.Values.ToArray();
        _pending.Clear();
        return result.WithEdits(edits);
    }

    private Migration Rule(string id, Func<MigrationContext, MigrationResult> run) =>
        Migration.Define(id, context => Finish(run(context)));

    internal Migration CheckEncoding() =>
        Migration.Define(
            "csharp.encoding",
            _ =>
            {
                var skipped = scanner.UnsupportedEncoding;
                if (skipped.Count == 0)
                {
                    var legacy = scanner.Files.Where(f => !f.IsUtf8).ToArray();
                    if (legacy.Length == 0)
                        return new MigrationResult();
                    var finding = UpgradeFinding.Decision(
                        "csharp.asciiEdits",
                        "csharp",
                        "preserveEncoding",
                        UpgradeSeverity.Info,
                        UpgradeDisposition.Advisory,
                        [.. legacy.Select(f => UpgradeEvidence.InApp(f.RelativePath, 0, ""))]
                    );
                    return new MigrationResult(findings: [finding]);
                }

                return new MigrationResult(
                    findings:
                    [
                        UpgradeFinding.Decision(
                            "v9.csharp.encoding",
                            "C#",
                            "convertEncoding",
                            UpgradeSeverity.Manual,
                            UpgradeDisposition.Manual,
                            [.. skipped.Select(path => UpgradeEvidence.InApp(path, 0, ""))]
                        ),
                    ]
                );
            }
        );

    public IEnumerable<Migration> BeforeRestore()
    {
        yield return CheckEncoding();
        yield return Rule("csharp.removeUnusedPdfFormatters", _ => new UnusedPdfFormatterMigration(scanner).Migrate());
        yield return Rule(
            "csharp.knownScenarios",
            _ =>
                scanner.HasSemanticModels
                    ? new KnownScenarioMigration(scanner).Migrate()
                    : new MigrationResult(findings: [UpgradeFinding.Skip("csharp.rewrite.scenariosNotChecked")])
        );
        yield return Rule(
            "csharp.openApiNamespace",
            _ =>
            {
                var log = new MigrationLog();
                var migration = new UsingNamespaceMigration(scanner, log);
                migration.Migrate("Microsoft.OpenApi.Models", "Microsoft.OpenApi", _programCsPathMatcher);
                return log.Result;
            }
        );
    }

    public IEnumerable<Migration> AfterRestore()
    {
        yield return Rule(
            "csharp.serviceTaskNamespace",
            _ =>
            {
                var log = new MigrationLog();
                var migration = new UsingNamespaceMigration(scanner, log);
                migration.Migrate(ServiceTaskOldNamespace, ServiceTaskNewNamespace, _allCSharpFilesMatcher);
                return log.Result;
            }
        );
        yield return Rule(
            "csharp.eFormidlingHookSignatures",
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
            _ =>
            {
                var log = new MigrationLog();
                var migration = new UsingNamespaceMigration(scanner, log);
                foreach (var (oldNamespace, newNamespace) in EFormidlingNamespaces)
                {
                    migration.Migrate(oldNamespace, newNamespace, _allCSharpFilesMatcher);
                }

                return log.Result;
            }
        );
        yield return Rule(
            "csharp.eFormidlingRegistration",
            _ => new EFormidlingRegistrationMigration(scanner).Migrate()
        );
        yield return Rule(
            "csharp.cancellationTokenParameters",
            context => new CancellationTokenParameterMigration(scanner).Migrate(context.CancellationToken)
        );
        yield return Rule(
            "csharp.correspondenceApis",
            context => new CorrespondenceApiMigration(scanner).Migrate(context.CancellationToken)
        );
        yield return Rule(
            "csharp.platformHttpExceptionApis",
            _ => new PlatformHttpExceptionApiMigration(scanner).Migrate()
        );
        yield return Rule("csharp.notificationClients", _ => new NotificationClientMigration(scanner).Migrate());
        yield return Rule(
            "csharp.exclusiveGatewaySignature",
            context => new ExclusiveGatewaySignatureMigration(scanner).Migrate(context.CancellationToken)
        );
        yield return Rule(
            "csharp.previewPipelines",
            context => new PreviewPipelineMigration(scanner).Migrate(context.CancellationToken)
        );
        yield return Rule(
            "csharp.processTaskLifecycle",
            context => new ProcessTaskLifecycleMigration(scanner).Migrate(context.CancellationToken)
        );
        yield return Rule("csharp.asyncSuffixApis", _ => new AsyncSuffixApiMigration(scanner).Migrate());
        yield return Rule("csharp.misspelledApis", _ => new MisspelledApiMigration(scanner).Migrate());
        yield return Rule(
            "csharp.fileAnalysisNamespace",
            _ =>
            {
                var log = new MigrationLog();
                var migration = new UsingNamespaceMigration(scanner, log);
                migration.Migrate(
                    "Altinn.App.Core.Features.FileAnalyzis",
                    "Altinn.App.Core.Features.FileAnalysis",
                    _allCSharpFilesMatcher
                );
                return log.Result;
            }
        );
        yield return Rule("csharp.textService", _ => new TextServiceMigration(scanner).Migrate());
        yield return Rule("csharp.appMetadataProperties", _ => new AppMetadataPropertyMigration(scanner).Migrate());
        yield return Rule(
            "csharp.appResourcesParameterNames",
            _ => new AppResourcesParameterNameMigration(scanner).Migrate()
        );
        yield return Rule(
            "csharp.removeRedundantUsingDirectives",
            _ => RedundantUsingDirectiveMigration.Run(scanner, ProjectGlobalUsings.Read(projectFile))
        );
        yield return RemovedApiCheck();
    }

    // The detector also works against untouched source when package selection failed.
    internal Migration RemovedApiCheck() =>
        Migration.CheckSource("csharp.removedApis", _ => RemovedApis(scanner, projectFile));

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
            ? new MigrationResult(findings: [UpgradeFinding.Skip("texts.incompleteCatalog")])
            : new ValidationDescriptionTextKeyMigration(scanner, textIds, renamedTextIds).Migrate();
        var calls = new CreateValidationIssueDescriptionMigration(scanner).Migrate();
        return Finish(new MigrationResult(findings: [.. initializers.Findings, .. calls.Findings]));
    }
}
