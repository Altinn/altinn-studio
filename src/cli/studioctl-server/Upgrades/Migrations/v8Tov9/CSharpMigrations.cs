using System.Text.RegularExpressions;
using Altinn.Studio.StudioctlServer.Upgrades.Migrations.ProjectFile;
using Altinn.Studio.StudioctlServer.Upgrades.Migrations.v8Tov9.CSharpApiMigration;
using Altinn.Studio.StudioctlServer.Upgrades.Migrations.v8Tov9.KnownScenarios;

namespace Altinn.Studio.StudioctlServer.Upgrades.Migrations.v8Tov9;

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

    private Migration Rule(string id, string name, string unchanged, Func<MigrationContext, MigrationResult> run) =>
        Migration.Define(id, name, unchanged, context => Finish(run(context)));

    internal Migration CheckEncoding() =>
        Migration.Define(
            "csharp.encoding",
            "C# source files",
            "All C# sources use UTF-8",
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

                const string guidance =
                    "Save the listed files as UTF-8 and rerun the upgrade. Their C# rewrites and API checks were skipped.";
                return new MigrationResult(
                    [new($"{guidance} Files: {string.Join(", ", skipped)}", UpgradeMessageStatus.Todo)],
                    findings:
                    [
                        new UpgradeFinding(
                            "v9.csharp.encoding",
                            "C#",
                            "convertEncoding",
                            "",
                            UpgradeSeverity.Manual,
                            "Convert unreadable C# files to UTF-8",
                            guidance,
                            [.. skipped.Select(path => UpgradeEvidence.InApp(path, 0, ""))]
                        ),
                    ]
                );
            }
        );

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
                    : new MigrationResult([
                        new("Not checked without the app's v8 compilation", UpgradeMessageStatus.Skip),
                    ])
        );
        yield return Rule(
            "csharp.openApiNamespace",
            "OpenAPI namespace",
            "No changes",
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
            "IServiceTask namespace",
            "No changes",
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
            _ =>
            {
                var log = new MigrationLog();
                var globalNamespaces = ProjectGlobalUsings.Read(projectFile);
                if (globalNamespaces.Count == 0)
                {
                    log.Skip("The project file declares no global usings");
                    return log.Result;
                }

                var migration = new RedundantUsingDirectiveMigration(scanner, globalNamespaces, log);
                if (migration.Migrate() == 0)
                {
                    log.Skip("No using directive duplicates the project's global usings");
                }

                return log.Result;
            }
        );
        yield return RemovedApiCheck();
    }

    // The detector also works against untouched source when package selection failed.
    internal Migration RemovedApiCheck() =>
        Migration.CheckSource(
            "csharp.removedApis",
            "Removed v9 C# APIs",
            "No removed or changed v9 C# APIs in use",
            _ => ValueTask.FromResult(RemovedApis(scanner, projectFile))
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

    internal async Task<MigrationResult> ValidationTextKeys(string projectFolder)
    {
        var textIds = await AppTextResources.ReadIds(projectFolder);
        var renamedTextIds = TextResourceKeyMigration.KeyRenames.ToDictionary(
            rename => rename.Old,
            rename => rename.New,
            StringComparer.Ordinal
        );
        var initializers = new ValidationDescriptionTextKeyMigration(scanner, textIds, renamedTextIds).Migrate();
        var calls = new CreateValidationIssueDescriptionMigration(scanner).Migrate();
        return Finish(new MigrationResult([.. initializers.Messages, .. calls.Messages]));
    }
}
