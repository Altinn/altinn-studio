using System.Text.RegularExpressions;
using Altinn.Studio.Cli.Upgrade.ProjectFile;
using Altinn.Studio.Cli.Upgrade.v8Tov9.CSharpApiMigration;
using Altinn.Studio.Cli.Upgrade.v8Tov9.DatepickerMigration;
using Altinn.Studio.Cli.Upgrade.v8Tov9.DeprecatedLayoutPropertiesMigration;
using Altinn.Studio.Cli.Upgrade.v8Tov9.IndexMigration;
using Altinn.Studio.Cli.Upgrade.v8Tov9.KnownScenarios;
using Altinn.Studio.Cli.Upgrade.v8Tov9.LayoutSetsMigration;
using Altinn.Studio.Cli.Upgrade.v8Tov9.NavigationButtonsMigration;
using Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration;
using Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration.CalculationExpressions;
using Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration.ConditionalRenderingRules;
using Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration.DataProcessingRules;
using NuGet.Versioning;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

internal sealed record V8Tov9UpgradeOptions(
    string ProjectFolder,
    string ProjectFile,
    int TargetMajorVersion,
    string TargetFramework,
    bool SkipCsprojUpgrade,
    bool ConvertPackageReferences,
    string? StudioRoot,
    UpgradeReport Report,
    TextWriter Error,
    CancellationToken CancellationToken,
    bool SkipSemanticAnalysis = false,
    bool SkipBuildCheck = false
);

internal static class V8Tov9Upgrade
{
    private sealed record RuleMigrationOutcome(
        int ExitCode,
        IReadOnlySet<string> LayoutSetsToKeep,
        bool CanCleanUp = true
    );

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

    // Namespace the v9 app template imports globally; it holds the interfaces app code implements.
    private const string FeaturesNamespace = "Altinn.App.Core.Features";

    private const string MinimumPackageVersion = "9.0.0-preview.10";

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

    internal static async Task<int> RunAsync(V8Tov9UpgradeOptions options)
    {
        using var outputScope = UpgradeConsole.Use(options.Report, options.Error);
        var projectFolder = options.ProjectFolder;
        if (!Directory.Exists(projectFolder))
            return WriteError($"Project folder does not exist: {projectFolder}");

        FileAttributes attr = File.GetAttributes(projectFolder);
        if ((attr & FileAttributes.Directory) != FileAttributes.Directory)
            return WriteError($"Project folder is not a directory: {projectFolder}");

        var projectFile = Path.Combine(projectFolder, options.ProjectFile);
        if (!File.Exists(projectFile))
            return WriteError($"Project file does not exist: {projectFile}");

        var projectChecks = new ProjectChecks.ProjectChecks(projectFile);
        var alreadyTargetsV9 = projectChecks.IsTargetVersion();
        var usesProjectReferences = projectChecks.HasAltinnProjectReferences();
        if (!projectChecks.SupportedSourceVersion() && !alreadyTargetsV9)
            return WriteError(
                $"Version(s) in project file {projectFile} are not supported for the 'v8Tov9' upgrade. "
                    + "This upgrade starts with apps on version 8.x.x and can resume apps already moved to 9.x.x. "
                    + "Please ensure Altinn.App.Api and any explicit Altinn.App.Core reference use the same supported major version.",
                exitCode: ExitUnsupportedVersion
            );

        // The assembly gets its new name before the C# source view below reads the app's files, so that the view, and
        // every step that writes a file from it, has the renamed code.
        options.CancellationToken.ThrowIfCancellationRequested();
        var returnCode = await MigrateAssemblyName(projectFolder, projectFile);

        // The C# source view is created — and, unless disabled, compiled — *before* the csproj bump:
        // the symbols the detectors look for are precisely the ones v9 removes, so only the current
        // (v8) dependency graph resolves them. The one scanner is shared by every C# step below;
        // rewriters keep it (and its semantic models) current through CSharpSourceScanner.Update.
        options.CancellationToken.ThrowIfCancellationRequested();
        var scanner = alreadyTargetsV9
            ? CSharpSourceScanner.ForProject(projectFile)
            : await CreateSourceScanner(projectFolder, projectFile, options);

        options.CancellationToken.ThrowIfCancellationRequested();
        var projectResult = options.SkipCsprojUpgrade
            ? ExitSuccess
            : await UpgradeProject(options, projectFile, projectChecks);
        returnCode = CombineExitCodes(returnCode, projectResult);
        string? appPackageVersion = null;

        // Runs on resumed upgrades too. A companion failure does not suppress package downgrade repair.
        if (!options.SkipCsprojUpgrade && projectResult == ExitSuccess)
        {
            options.CancellationToken.ThrowIfCancellationRequested();
            returnCode = CombineExitCodes(
                returnCode,
                await MigrateDockerfile(
                    projectFolder,
                    AppTargetFrameworkMigration.BaseFramework(options.TargetFramework)
                )
            );
            options.CancellationToken.ThrowIfCancellationRequested();
            returnCode = CombineExitCodes(returnCode, await MigrateDependentProjects(projectFolder, projectFile));
        }

        // Run every remaining migration and report the worst result. Their order is deliberate:
        // C# rewriting precedes removed-API checks; layout edits share one parse/write lifecycle;
        // layout-set relocation happens only after all legacy paths have been consumed.
        options.CancellationToken.ThrowIfCancellationRequested();
        returnCode = CombineExitCodes(returnCode, await RemoveSwashbucklePackage(projectFile));

        options.CancellationToken.ThrowIfCancellationRequested();
        returnCode = CombineExitCodes(returnCode, await RemoveLoggingDebugPackage(projectFile));

        options.CancellationToken.ThrowIfCancellationRequested();
        returnCode = CombineExitCodes(returnCode, await EnableImplicitUsings(projectFile));

        // Runs before the other C# rewrites, while the code still matches the v8 compilation it relies on.
        options.CancellationToken.ThrowIfCancellationRequested();
        returnCode = CombineExitCodes(returnCode, await RemoveUnusedPdfFormatters(scanner));

        // Also before the other C# rewrites: the scenarios bind against the same v8 compilation.
        options.CancellationToken.ThrowIfCancellationRequested();
        returnCode = CombineExitCodes(returnCode, ApplyKnownScenarios(scanner));

        options.CancellationToken.ThrowIfCancellationRequested();
        returnCode = CombineExitCodes(returnCode, await MigrateOpenApiNamespace(scanner));

        // The v9 Altinn.App packages raise some transitive dependency floors; an app pinning them lower
        // fails to restore (NU1605). Run after a successful project upgrade, including resumed v9 apps.
        // Altinn.Codelists moves first, so that restore checks the floors of the version the app ends up with.
        if (
            !options.SkipCsprojUpgrade
            && projectResult == ExitSuccess
            && !options.ConvertPackageReferences
            && !usesProjectReferences
        )
        {
            options.CancellationToken.ThrowIfCancellationRequested();
            returnCode = CombineExitCodes(
                returnCode,
                await UpgradeCodelistsPackage(
                    projectFolder,
                    projectFile,
                    options.TargetMajorVersion,
                    options.CancellationToken
                )
            );

            options.CancellationToken.ThrowIfCancellationRequested();
            var downgradeResult = await MigrateNuGetDowngrades(projectFolder, projectFile, options.CancellationToken);
            returnCode = CombineExitCodes(returnCode, downgradeResult);
            if (downgradeResult == ExitSuccess)
                appPackageVersion = new ProjectChecks.ProjectChecks(projectFile).AppPackageVersion();
        }

        // Before the IServiceTask namespace rewrite, while the v8 compilation still binds the service task types.
        options.CancellationToken.ThrowIfCancellationRequested();
        returnCode = CombineExitCodes(returnCode, MigrateServiceTaskExecute(scanner, options.CancellationToken));

        options.CancellationToken.ThrowIfCancellationRequested();
        returnCode = CombineExitCodes(returnCode, await MigrateServiceTaskNamespace(scanner));

        // Before the eFormidling namespace rewrite, which leaves the receivers' Receiver type unbindable in the
        // v8 compilation that finds the implementations.
        options.CancellationToken.ThrowIfCancellationRequested();
        returnCode = CombineExitCodes(
            returnCode,
            MigrateEFormidlingHookSignatures(scanner, projectFile, options.CancellationToken)
        );

        options.CancellationToken.ThrowIfCancellationRequested();
        returnCode = CombineExitCodes(returnCode, await MigrateEFormidlingClientNamespaces(scanner));

        options.CancellationToken.ThrowIfCancellationRequested();
        returnCode = CombineExitCodes(returnCode, await MigrateEFormidlingRegistration(scanner));

        options.CancellationToken.ThrowIfCancellationRequested();
        returnCode = CombineExitCodes(
            returnCode,
            MigrateCancellationTokenParameters(scanner, options.CancellationToken)
        );

        options.CancellationToken.ThrowIfCancellationRequested();
        returnCode = CombineExitCodes(returnCode, MigrateCorrespondenceApis(scanner, options.CancellationToken));

        options.CancellationToken.ThrowIfCancellationRequested();
        returnCode = CombineExitCodes(returnCode, await MigratePlatformHttpExceptionApis(scanner));

        options.CancellationToken.ThrowIfCancellationRequested();
        returnCode = CombineExitCodes(returnCode, MigrateNotificationClients(scanner));

        options.CancellationToken.ThrowIfCancellationRequested();
        returnCode = CombineExitCodes(returnCode, MigrateExclusiveGatewaySignature(scanner, options.CancellationToken));

        // Before the lifecycle step, so that it counts a DefineStart, DefineEnd or DefineAbandon this one moved to the
        // lifecycle builder as the task's own, instead of adding a second.
        options.CancellationToken.ThrowIfCancellationRequested();
        returnCode = CombineExitCodes(returnCode, MigratePreviewPipelines(scanner, options.CancellationToken));
        returnCode = CombineExitCodes(returnCode, MigrateProcessTaskLifecycle(scanner, options.CancellationToken));

        options.CancellationToken.ThrowIfCancellationRequested();
        returnCode = CombineExitCodes(returnCode, await MigrateAsyncSuffixApis(scanner));

        // After the Async suffix step, which completes the two-argument RemoveHiddenDataAsync calls while the
        // option is still there to count.
        options.CancellationToken.ThrowIfCancellationRequested();
        returnCode = CombineExitCodes(returnCode, await MigrateRemovedArguments(scanner));

        options.CancellationToken.ThrowIfCancellationRequested();
        returnCode = CombineExitCodes(returnCode, await MigrateMisspelledApis(scanner));

        options.CancellationToken.ThrowIfCancellationRequested();
        returnCode = CombineExitCodes(returnCode, await MigrateFileAnalysisNamespace(scanner));

        options.CancellationToken.ThrowIfCancellationRequested();
        returnCode = CombineExitCodes(returnCode, await MigrateTextService(scanner));

        options.CancellationToken.ThrowIfCancellationRequested();
        returnCode = CombineExitCodes(returnCode, await MigrateAppMetadataProperties(scanner));

        options.CancellationToken.ThrowIfCancellationRequested();
        returnCode = CombineExitCodes(returnCode, await MigrateAppResourcesParameterNames(scanner));

        // Last of the C# rewrites, so the using directives the steps above leave behind are covered
        // too. The rule migration further down generates its code without the redundant usings.
        options.CancellationToken.ThrowIfCancellationRequested();
        returnCode = CombineExitCodes(returnCode, RemoveRedundantUsingDirectives(scanner, projectFile));

        options.CancellationToken.ThrowIfCancellationRequested();
        returnCode = CombineExitCodes(returnCode, await CheckRemovedCSharpApis(scanner, projectFile));

        // Before every step that reads the process (the Maskinporten scopes, the PDF, eFormidling and Fiks Arkiv
        // migrations, the feedback task check), so they see these tasks as the service tasks they are in v9.
        options.CancellationToken.ThrowIfCancellationRequested();
        returnCode = CombineExitCodes(returnCode, await MigrateServiceTaskElements(projectFolder));

        options.CancellationToken.ThrowIfCancellationRequested();
        returnCode = CombineExitCodes(returnCode, await CheckMaskinportenSettingsSection(scanner, projectFolder));

        options.CancellationToken.ThrowIfCancellationRequested();
        returnCode = CombineExitCodes(returnCode, await CheckAppSettingsRemovedKeys(projectFile));

        options.CancellationToken.ThrowIfCancellationRequested();
        returnCode = CombineExitCodes(returnCode, await RemoveGeneralSettingsHostName(projectFile));

        options.CancellationToken.ThrowIfCancellationRequested();
        returnCode = CombineExitCodes(returnCode, await RemoveJsonObjectInDataResponseFlag(projectFile));

        options.CancellationToken.ThrowIfCancellationRequested();
        returnCode = CombineExitCodes(returnCode, await RemoveEnforceDataTypeTaskIdSetting(projectFile));

        options.CancellationToken.ThrowIfCancellationRequested();
        returnCode = CombineExitCodes(returnCode, await CheckAppFileNameCase(projectFile));

        options.CancellationToken.ThrowIfCancellationRequested();
        returnCode = CombineExitCodes(returnCode, await MigrateLaunchSettings(projectFile));

        options.CancellationToken.ThrowIfCancellationRequested();
        returnCode = CombineExitCodes(returnCode, await MigrateTextResourceKeys(projectFolder));

        // After the text key renames, so a description set to a renamed key moves to the new key.
        options.CancellationToken.ThrowIfCancellationRequested();
        returnCode = CombineExitCodes(returnCode, await MigrateValidationDescriptionTextKeys(scanner, projectFolder));

        options.CancellationToken.ThrowIfCancellationRequested();
        var layoutOutcome = await MigrateLayouts(projectFolder);
        returnCode = CombineExitCodes(returnCode, layoutOutcome.ExitCode);

        options.CancellationToken.ThrowIfCancellationRequested();
        returnCode = CombineExitCodes(returnCode, await MigrateRequiredIndicatorTexts(projectFolder));

        options.CancellationToken.ThrowIfCancellationRequested();
        returnCode = CombineExitCodes(returnCode, await MigrateOptionalIndicatorSettings(projectFolder));

        // Normalize existing v8 calculations before merging generated rules into the v9 list.
        options.CancellationToken.ThrowIfCancellationRequested();
        returnCode = CombineExitCodes(returnCode, await MigrateCalculationLists(projectFolder));

        var dataProcessorOutcome = await GenerateDataProcessors(projectFolder);
        returnCode = CombineExitCodes(returnCode, dataProcessorOutcome.ExitCode);

        options.CancellationToken.ThrowIfCancellationRequested();
        var layoutSetsToKeep = layoutOutcome
            .LayoutSetsToKeep.Concat(dataProcessorOutcome.LayoutSetsToKeep)
            .ToHashSet(StringComparer.Ordinal);
        if (layoutOutcome.CanCleanUp && dataProcessorOutcome.CanCleanUp)
        {
            returnCode = CombineExitCodes(returnCode, await CleanupLegacyRuleFiles(projectFolder, layoutSetsToKeep));

            options.CancellationToken.ThrowIfCancellationRequested();
            returnCode = CombineExitCodes(returnCode, await MigrateLayoutSetsToTaskUi(projectFolder, layoutSetsToKeep));
        }
        else
        {
            UpgradeConsole.Todo(
                "Kept all legacy rule files and layout-set folders because a migration failed. Resolve the reported error before rerunning."
            );
        }

        // After the layout-set conversion, so a subform PDF task's folder is ui/<taskId> and the subform's folder is
        // named after its layout set, and before the service task page step, which deals with what the task's folder
        // holds once the Subform component copy is gone.
        options.CancellationToken.ThrowIfCancellationRequested();
        returnCode = CombineExitCodes(returnCode, await MigrateSubformPdfConfig(projectFolder));

        options.CancellationToken.ThrowIfCancellationRequested();
        returnCode = CombineExitCodes(returnCode, await MigrateInvalidValidationMasks(projectFolder));

        options.CancellationToken.ThrowIfCancellationRequested();
        returnCode = CombineExitCodes(returnCode, await MigrateIndexCshtml(projectFolder));

        // After the layout migrations and the layout-set conversion, so a service task's folder is ui/<taskId> and
        // holds v9 layouts.
        options.CancellationToken.ThrowIfCancellationRequested();
        returnCode = CombineExitCodes(returnCode, await MigrateServiceTaskPages(projectFolder));

        options.CancellationToken.ThrowIfCancellationRequested();
        returnCode = CombineExitCodes(returnCode, await CheckNavigationValidation(projectFolder));

        options.CancellationToken.ThrowIfCancellationRequested();
        returnCode = CombineExitCodes(returnCode, await MigrateDataTypeTaskIds(projectFolder));

        options.CancellationToken.ThrowIfCancellationRequested();
        returnCode = CombineExitCodes(returnCode, await MigratePdfServiceTasks(projectFolder, scanner));

        options.CancellationToken.ThrowIfCancellationRequested();
        returnCode = CombineExitCodes(returnCode, await MigrateServiceOwnerPolicy(projectFolder));

        options.CancellationToken.ThrowIfCancellationRequested();
        returnCode = CombineExitCodes(returnCode, await MigrateEFormidlingServiceTasks(projectFolder));

        options.CancellationToken.ThrowIfCancellationRequested();
        returnCode = CombineExitCodes(returnCode, await MigrateInsertedServiceTaskPolicy(projectFolder));

        // After the PDF and eFormidling migrations, so it can name a gateway after a service task they inserted.
        options.CancellationToken.ThrowIfCancellationRequested();
        returnCode = CombineExitCodes(returnCode, await RemoveGatewayActionGateways(projectFolder));

        options.CancellationToken.ThrowIfCancellationRequested();
        returnCode = CombineExitCodes(returnCode, await RemoveFeedbackTasksAfterFiksArkiv(projectFolder));

        options.CancellationToken.ThrowIfCancellationRequested();
        returnCode = CombineExitCodes(returnCode, await WarnFeedbackTasksBehindServiceTasks(projectFolder));

        // After the eFormidling migration, which can add an eFormidling task, and before the Fiks Arkiv settings
        // step removes MarkInstanceComplete, which it reads.
        options.CancellationToken.ThrowIfCancellationRequested();
        returnCode = CombineExitCodes(returnCode, await MigrateOnProcessEndConfirm(projectFolder));

        options.CancellationToken.ThrowIfCancellationRequested();
        returnCode = CombineExitCodes(returnCode, await WarnCustomTaskTypes(projectFolder));

        options.CancellationToken.ThrowIfCancellationRequested();
        returnCode = CombineExitCodes(returnCode, await MigrateRemoveHiddenDataSetting(projectFolder, projectFile));

        options.CancellationToken.ThrowIfCancellationRequested();
        returnCode = CombineExitCodes(returnCode, await MigrateFiksArkivSettings(projectFolder));

        options.CancellationToken.ThrowIfCancellationRequested();
        returnCode = CombineExitCodes(returnCode, await MigrateAllowedContributors(projectFolder));

        // After the PDF service task migration, so the PDF service tasks it adds are included.
        options.CancellationToken.ThrowIfCancellationRequested();
        returnCode = CombineExitCodes(returnCode, await MigrateGeneratedFileContentTypes(projectFolder));

        options.CancellationToken.ThrowIfCancellationRequested();
        returnCode = CombineExitCodes(returnCode, await MigrateSchemaRefs(projectFolder, appPackageVersion));

        // All source writers must finish first, including generated data processors and their Program.cs
        // registrations. Detection keeps the v8 view; spelling decisions use the actual upgraded project.
        await FinalizeGeneratedTypeReferencesAsync(
            scanner,
            options.SkipSemanticAnalysis,
            cancellationToken => TargetProjectLoader.LoadAsync(projectFolder, projectFile, cancellationToken),
            options.CancellationToken
        );

        // Last, so it builds what every step left. Skipped when the project file could not be upgraded, as the build
        // would be of the v8 project; with the semantic analysis, which the tests turn off because their fixtures do
        // not restore; and in tests whose fixture packages cannot build an app.
        var buildChecked = projectResult == ExitSuccess && !options.SkipSemanticAnalysis && !options.SkipBuildCheck;
        if (buildChecked)
        {
            options.CancellationToken.ThrowIfCancellationRequested();
            returnCode = CombineExitCodes(
                returnCode,
                await CheckBuild(projectFolder, projectFile, options.CancellationToken)
            );
        }

        // After the build, whose restore says which packages the app gets. An upgrade that leaves the project file
        // alone leaves its packages on v8 on purpose, and one that failed to upgrade it has already said so.
        if (!options.SkipCsprojUpgrade && projectResult == ExitSuccess)
        {
            returnCode = CombineExitCodes(returnCode, CheckV8Packages(projectFile, readRestoreResult: buildChecked));
        }

        return returnCode;
    }

    /// <summary>
    /// Lists the packages still built for v8: Altinn.App packages on a v8 version, and packages that depend on one.
    /// </summary>
    static int CheckV8Packages(string projectFile, bool readRestoreResult)
    {
        UpgradeConsole.BeginStep("Packages built for v8");
        try
        {
            var (result, readRestore) = V8PackageCheck.Check(projectFile, readRestoreResult);
            return ReportMigrationResult(
                result,
                cleanText: readRestore
                    ? "No package is built for v8"
                    : $"No Altinn.App package in {Path.GetFileName(projectFile)} is on a v8 version. Run dotnet build "
                        + "and the upgrade again to check the packages that come in through other packages too."
            );
        }
        catch (Exception ex)
        {
            return Fail("Error checking for packages built for v8", ex);
        }
    }

    /// <summary>
    /// Builds the upgraded app and lists its build errors as to-dos. An app that does not build is part of the
    /// manual follow-up: the errors usually come from the to-dos the other steps reported.
    /// </summary>
    internal static async Task<int> CheckBuild(
        string projectFolder,
        string projectFile,
        CancellationToken cancellationToken,
        Func<CancellationToken, Task<(string Output, int ExitCode)>>? build = null
    )
    {
        UpgradeConsole.BeginStep("Build");
        try
        {
            var (output, exitCode) = await (build ?? (token => BuildCheck.RunAsync(projectFolder, projectFile, token)))(
                cancellationToken
            );
            if (exitCode == 0)
            {
                UpgradeConsole.Ok("The upgraded app builds");
                return ExitSuccess;
            }

            var errors = BuildCheck.FindErrors(output, projectFolder);
            if (errors.Count == 0)
            {
                UpgradeConsole.Todo(
                    $"The upgraded app does not build yet: dotnet build exited with code {exitCode}. Run dotnet build "
                        + "to see why."
                );
                return ExitManualActionRequired;
            }

            UpgradeConsole.Todo(
                $"The upgraded app does not build yet: dotnet build reports {errors.Count} error(s). Fix them, then "
                    + "run dotnet build again."
            );
            foreach (var error in errors.Take(BuildCheck.MaxListedErrors))
                UpgradeConsole.Todo(error);
            if (errors.Count > BuildCheck.MaxListedErrors)
                UpgradeConsole.Todo(
                    $"... and {errors.Count - BuildCheck.MaxListedErrors} more. Run dotnet build to see them all."
                );
            return ExitManualActionRequired;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            UpgradeConsole.Todo(
                $"Could not build the upgraded app ({FileAccessDiagnostics.Describe(ex)}). Run dotnet build to check it."
            );
            return ExitManualActionRequired;
        }
    }

    /// <summary>
    /// Optional presentation cleanup. An unavailable target build leaves generated names qualified and
    /// does not change the upgrade's outcome or the manual work reported by earlier steps.
    /// </summary>
    internal static async Task FinalizeGeneratedTypeReferencesAsync(
        CSharpSourceScanner scanner,
        bool skipSemanticAnalysis,
        Func<CancellationToken, Task<TargetProjectAnalysis>> loadTarget,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!GeneratedTypeReferenceFinalizer.HasReferences(scanner))
        {
            return;
        }

        UpgradeConsole.BeginStep("Generated type names");
        if (skipSemanticAnalysis)
        {
            UpgradeConsole.Skip("Kept generated type names qualified because semantic analysis is disabled.");
            return;
        }

        try
        {
            using var target = await loadTarget(cancellationToken);
            if (target.Projects.Count == 0)
            {
                UpgradeConsole.Warning(
                    $"Kept generated type names qualified: target analysis is unavailable ({target.UnavailableReason})."
                );
                return;
            }

            var result = await GeneratedTypeReferenceFinalizer.FinalizeAsync(
                scanner,
                target.Projects,
                cancellationToken
            );
            if (result.ChangedFiles == 0)
            {
                UpgradeConsole.Skip(
                    result.SkipReason is { } reason
                        ? $"Kept generated type names qualified because {reason}."
                        : "Kept generated type names qualified where simplification could not be verified."
                );
            }
            else
            {
                UpgradeConsole.Ok(
                    $"Simplified generated type names in {result.ChangedFiles} file(s) against the upgraded project's "
                        + "Debug and Release configurations."
                );
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            UpgradeConsole.Warning(
                $"Could not finish simplifying generated type names ({exception.Message}). "
                    + "Remaining names were kept qualified."
            );
        }
    }

    /// <summary>
    /// Reports a migrator's result on the current step and maps it to an exit code. Messages are reported
    /// in the order the migrator produced them, so a to-do reads directly after the warning explaining why
    /// the upgrade could not do it for you. Any to-do means the step requires manual follow-up. A clean run
    /// reports <paramref name="cleanText"/> with <paramref name="cleanStatus"/> - Skip for a check that
    /// found nothing to act on, Ok (the default) for a migration that applied.
    /// </summary>
    private static int ReportMigrationResult(
        MigrationResult result,
        string cleanText,
        UpgradeMessageStatus cleanStatus = UpgradeMessageStatus.Ok
    )
    {
        foreach (var message in result.Messages)
        {
            UpgradeConsole.Message(message.Status, message.Text);
        }

        if (result.RequiresManualFollowUp)
            return ExitManualActionRequired;

        if (result.Messages.Count == 0)
            UpgradeConsole.Message(cleanStatus, cleanText);

        return ExitSuccess;
    }

    /// <summary>
    /// Reports that the current step failed, and returns its exit code. The report is the only place this
    /// goes: the rendered step already tells the reader which job failed and why.
    /// </summary>
    private static int Fail(string message)
    {
        UpgradeConsole.Failed(message);
        return ExitError;
    }

    /// <summary>
    /// Reports that the current step failed with <paramref name="exception"/>.
    /// </summary>
    private static int Fail(string description, Exception exception) =>
        Fail($"{description}: {FileAccessDiagnostics.Describe(exception)}");

    private static async Task<int> UpgradeProject(
        V8Tov9UpgradeOptions options,
        string projectFile,
        ProjectChecks.ProjectChecks projectChecks
    )
    {
        UpgradeConsole.BeginStep("Project file");

        AppTargetFrameworkMigration.Plan? frameworkPlan;
        try
        {
            var inspection = AppTargetFrameworkMigration.Inspect(projectFile, options.TargetFramework);
            foreach (var message in inspection.Result.Messages)
                UpgradeConsole.Message(message.Status, message.Text);
            frameworkPlan = inspection.Plan;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            UpgradeConsole.Todo(
                $"Could not read the app's target framework: {FileAccessDiagnostics.Describe(ex)}. Set one explicit, unconditional TargetFramework to {options.TargetFramework} manually before updating its packages, Dockerfile, and dependent projects."
            );
            return ExitManualActionRequired;
        }
        if (frameworkPlan is null)
            return ExitManualActionRequired;

        if (!options.ConvertPackageReferences && projectChecks.HasMixedAltinnReferences())
        {
            UpgradeConsole.Todo(
                "The app declares both Altinn.App package and project references. Select one dependency source and check its framework compatibility manually before updating the target framework, Dockerfile, and dependent projects."
            );
            return ExitManualActionRequired;
        }

        if (!options.ConvertPackageReferences && projectChecks.HasConditionalAltinnProjectReferences())
        {
            UpgradeConsole.Todo(
                "The app selects Altinn.App source references conditionally. Check the active dependency source and its framework compatibility manually before updating the target framework, Dockerfile, and dependent projects."
            );
            return ExitManualActionRequired;
        }

        if (
            !options.ConvertPackageReferences
            && projectChecks.IsTargetVersion()
            && projectChecks.HasAmbiguousPackageVersions()
        )
        {
            UpgradeConsole.Todo(
                $"The app uses floating or ranged Altinn.App v9 versions. Select compatible exact versions at least {MinimumPackageVersion} manually before updating its target framework, Dockerfile, and dependent projects."
            );
            return ExitManualActionRequired;
        }

        if (
            !options.ConvertPackageReferences
            && projectChecks.HasUnsupportedInheritedPackageVersions(MinimumPackageVersion)
        )
        {
            UpgradeConsole.Todo(
                $"Altinn.App references in Directory.Build.props have incompatible or unknown versions, or are pull request builds (.Experimental). Set the released packages at compatible exact v9 versions at least {MinimumPackageVersion} there manually before updating the app's target framework, Dockerfile, and dependent projects."
            );
            return ExitManualActionRequired;
        }

        if (options.ConvertPackageReferences && projectChecks.HasInheritedAltinnPackageReferences())
        {
            return Fail(
                "Altinn.App package references remain in imported properties. Convert those references manually before targeting the source libraries' framework."
            );
        }

        // Finish preparation before mutating the in-memory project. Each operation then changes
        // both framework and dependencies together and writes the project once.
        try
        {
            options.CancellationToken.ThrowIfCancellationRequested();
            string? sourceRoot = null;
            string? targetVersion = null;
            if (options.ConvertPackageReferences)
                sourceRoot = ValidateConversionRoot(options.ProjectFolder, options.StudioRoot);
            else if (!projectChecks.HasAltinnProjectReferences())
            {
                targetVersion = await V9PackageVersionResolver.ResolveLatestTargetVersion(
                    options.ProjectFolder,
                    options.TargetMajorVersion,
                    MinimumPackageVersion,
                    projectChecks.ReferencesFiksClient(),
                    options.CancellationToken
                );
            }

            var rewriter = new ProjectFileRewriter(
                projectFile,
                targetVersion: targetVersion ?? MinimumPackageVersion,
                targetFramework: frameworkPlan.TargetFramework
            );
            if (sourceRoot is not null)
            {
                var leftOut = await rewriter.ConvertToProjectReferences(sourceRoot, options.CancellationToken);
                if (leftOut.Count > 0)
                {
                    UpgradeConsole.Warning(
                        $"Left out {string.Join(", ", leftOut)}: the project reference that took the place of both "
                            + "package references sets that to another value. Set it there if the app needs it."
                    );
                }
                UpgradeConsole.Ok($"Altinn.App package references replaced with project references into {sourceRoot}");
            }
            else if (targetVersion is not null)
            {
                if (rewriter.PullRequestBuildsOverlappingReleasedReferences() is { Count: > 0 } overlapping)
                {
                    UpgradeConsole.Todo(
                        $"{string.Join(", ", overlapping)} can apply together with a reference to the released package. "
                            + "The upgrade moves a pull request build to the released package, and restore refuses two "
                            + "references to one package. Remove one of them, or set conditions that cannot hold at once, "
                            + "and run the upgrade again."
                    );
                    return ExitManualActionRequired;
                }

                var released = await rewriter.Upgrade(preserveNewerPackageVersions: true, options.CancellationToken);
                var target = NuGetVersion.Parse(targetVersion);
                foreach (var build in released)
                {
                    var name = ProjectFileRewriter.AppPackageName(build.Package);
                    var releasedVersion = build.ReleasedVersion ?? targetVersion;
                    var releasedPin = PinnedPackageVersion.Parse(releasedVersion) ?? target;
                    var after = PinnedPackageVersion.Parse(build.Version) is { } version && version > releasedPin;
                    var replacedText = after
                        ? $"{build.Package} {build.Version} is a pull request build of a version after {releasedVersion}. "
                            + $"Replaced it with the released {name} {releasedVersion}, which does not have that pull "
                            + "request's changes. Set a release that has them, if the app needs them."
                        : $"{build.Package} {build.Version} is a pull request build. Replaced it with the released "
                            + $"{name} {releasedVersion}, which has that pull request's changes only if it was merged "
                            + "before that release.";
                    if (build.LeftOut.Count > 0)
                    {
                        replacedText +=
                            $" Its {string.Join(", ", build.LeftOut)} was left out, as the {name} reference sets that "
                            + "to another value. Set it there if the app needs it.";
                    }

                    UpgradeConsole.Warning(replacedText);
                }

                UpgradeConsole.Ok(
                    $"Altinn.App packages are at least {targetVersion}, target framework {frameworkPlan.TargetFramework}"
                );
            }
            else
                await rewriter.SetTargetFramework(options.CancellationToken);

            if (
                string.Equals(
                    frameworkPlan.CurrentFramework,
                    frameworkPlan.TargetFramework,
                    StringComparison.OrdinalIgnoreCase
                )
            )
                UpgradeConsole.Skip($"Already targets {frameworkPlan.CurrentFramework}");
            else
                UpgradeConsole.Ok(
                    $"Target framework moved from {frameworkPlan.CurrentFramework} to {frameworkPlan.TargetFramework}"
                );

            return ExitSuccess;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Fail("Error upgrading project file", ex);
        }
    }

    static async Task<int> MigrateAssemblyName(string projectFolder, string projectFile)
    {
        UpgradeConsole.BeginStep("Assembly name");
        try
        {
            return await AssemblyNameMigration.Migrate(projectFolder, projectFile);
        }
        catch (Exception ex)
        {
            return Fail("Error renaming the assembly", ex);
        }
    }

    static async Task<int> MigrateDockerfile(string projectFolder, string targetFramework)
    {
        UpgradeConsole.BeginStep("Dockerfile");
        try
        {
            return await DockerfileMigration.Migrate(projectFolder, targetFramework);
        }
        catch (Exception ex)
        {
            return Fail("Error migrating Dockerfile", ex);
        }
    }

    static async Task<int> MigrateDependentProjects(string projectFolder, string projectFile)
    {
        UpgradeConsole.BeginStep("Dependent projects");
        try
        {
            return await DependentProjectsMigration.Migrate(projectFolder, projectFile);
        }
        catch (Exception ex)
        {
            return Fail("Error moving dependent projects to the new target framework", ex);
        }
    }

    static async Task<int> RemoveSwashbucklePackage(string projectFile)
    {
        UpgradeConsole.BeginStep("Swashbuckle package");
        try
        {
            var rewriter = new ProjectFileRewriter(projectFile);
            if (await rewriter.RemovePackageReference("Swashbuckle.AspNetCore"))
            {
                UpgradeConsole.Ok("Swashbuckle.AspNetCore package reference removed");
            }
            else
            {
                UpgradeConsole.Skip("No Swashbuckle.AspNetCore package reference");
            }

            return ExitSuccess;
        }
        catch (Exception ex)
        {
            return Fail("Error removing Swashbuckle.AspNetCore package reference", ex);
        }
    }

    // net10.0's shared framework now carries Microsoft.Extensions.Logging.Debug's DebugLoggerProvider
    // itself, so an app's own explicit reference to the (older) NuGet package collides with it at
    // build time (CS0433, ambiguous 'DebugLoggerProvider'). The provider is still wired up by default
    // through WebApplication.CreateBuilder, so dropping the package reference loses nothing.
    static async Task<int> RemoveLoggingDebugPackage(string projectFile)
    {
        UpgradeConsole.BeginStep("Logging.Debug package");
        try
        {
            var rewriter = new ProjectFileRewriter(projectFile);
            if (await rewriter.RemovePackageReference("Microsoft.Extensions.Logging.Debug"))
            {
                UpgradeConsole.Ok("Microsoft.Extensions.Logging.Debug package reference removed");
            }
            else
            {
                UpgradeConsole.Skip("No Microsoft.Extensions.Logging.Debug package reference");
            }

            return ExitSuccess;
        }
        catch (Exception ex)
        {
            return Fail("Error removing Microsoft.Extensions.Logging.Debug package reference", ex);
        }
    }

    // v9 apps get the SDK's implicit usings plus Altinn.App.Core.Features as a global using, so app
    // code (data processors, validators, ...) compiles without a using block for the namespaces it
    // needs most. File-level usings that become redundant are harmless: the compiler reports them
    // only as hidden diagnostics.
    static async Task<int> EnableImplicitUsings(string projectFile)
    {
        UpgradeConsole.BeginStep("Implicit usings");
        try
        {
            var rewriter = new ProjectFileRewriter(projectFile);
            var change = await rewriter.EnableImplicitUsings(FeaturesNamespace);
            if (!change.Any)
            {
                UpgradeConsole.Skip($"Implicit usings already enabled with {FeaturesNamespace} as a global using");
                return ExitSuccess;
            }

            if (change.EnabledImplicitUsings)
                UpgradeConsole.Ok("ImplicitUsings enabled in the project file");

            foreach (var ns in change.AddedNamespaces)
                UpgradeConsole.Ok($"{ns} added as a global using");

            return ExitSuccess;
        }
        catch (Exception ex)
        {
            return Fail("Error enabling implicit usings", ex);
        }
    }

    static int RemoveRedundantUsingDirectives(CSharpSourceScanner scanner, string projectFile)
    {
        UpgradeConsole.BeginStep("Redundant using directives");
        try
        {
            var globalNamespaces = ProjectGlobalUsings.Read(projectFile);
            if (globalNamespaces.Count == 0)
            {
                UpgradeConsole.Skip("The project file declares no global usings");
                return ExitSuccess;
            }

            var migration = new RedundantUsingDirectiveMigration(scanner, globalNamespaces);
            if (migration.Migrate() == 0)
            {
                UpgradeConsole.Skip("No using directive duplicates the project's global usings");
            }

            return ExitSuccess;
        }
        catch (Exception ex)
        {
            return Fail("Error removing redundant using directives", ex);
        }
    }

    /// <summary>
    /// Parses the app's C# source once, shared by every C# migration step. Unless disabled, it first
    /// restores and compiles the app against its current (v8) packages so detection can use exact
    /// symbol information; when that fails (the app does not compile, no matching SDK, offline), the
    /// scanner degrades to syntax-only and detection over-reports rather than misses.
    /// </summary>
    static async Task<CSharpSourceScanner> CreateSourceScanner(
        string projectFolder,
        string projectFile,
        V8Tov9UpgradeOptions options
    )
    {
        if (options.SkipSemanticAnalysis)
        {
            return CSharpSourceScanner.ForProject(projectFile);
        }

        var semantic = await V8CompilationLoader.LoadAsync(projectFolder, projectFile, options.CancellationToken);
        return CSharpSourceScanner.ForProject(projectFile, semantic.Compilation);
    }

    static async Task<int> MigrateOpenApiNamespace(CSharpSourceScanner scanner)
    {
        UpgradeConsole.BeginStep("OpenAPI namespace");
        try
        {
            var migration = new UsingNamespaceMigration(scanner);
            migration.Migrate("Microsoft.OpenApi.Models", "Microsoft.OpenApi", _programCsPathMatcher);
            return ExitSuccess;
        }
        catch (Exception ex)
        {
            return Fail("Error migrating OpenAPI namespace in Program.cs", ex);
        }
    }

    /// <summary>
    /// Raises explicit package versions to the floors the v9 Altinn.App packages require (NU1605
    /// downgrades), driven dynamically by parsing <c>dotnet restore</c> output.
    /// </summary>
    static async Task<int> UpgradeCodelistsPackage(
        string projectFolder,
        string projectFile,
        int targetMajorVersion,
        CancellationToken cancellationToken
    )
    {
        UpgradeConsole.BeginStep("Altinn.Codelists package");
        try
        {
            var result = await CodelistsPackageMigration.Migrate(
                projectFile,
                targetMajorVersion,
                packageId => V9PackageVersionResolver.SearchPackageVersions(packageId, projectFolder, cancellationToken)
            );
            return ReportMigrationResult(
                result,
                cleanText: $"No {CodelistsPackageMigration.PackageId} reference older than v{targetMajorVersion}",
                cleanStatus: UpgradeMessageStatus.Skip
            );
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Fail($"Error upgrading {CodelistsPackageMigration.PackageId}", ex);
        }
    }

    static async Task<int> MigrateNuGetDowngrades(
        string projectFolder,
        string projectFile,
        CancellationToken cancellationToken
    )
    {
        UpgradeConsole.BeginStep("NuGet downgrades");
        try
        {
            var resolver = new NuGetDowngradeResolver();
            var result = await resolver.ResolveAsync(projectFolder, projectFile, cancellationToken);
            return ReportMigrationResult(result, cleanText: "No package downgrades against the v9 dependency floors");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Fail("Error resolving package downgrades", ex);
        }
    }

    /// <summary>
    /// Rewrites the eFormidling client namespace usings across all app C# files.
    /// </summary>
    static async Task<int> MigrateEFormidlingClientNamespaces(CSharpSourceScanner scanner)
    {
        UpgradeConsole.BeginStep("eFormidling client namespaces");
        try
        {
            var migration = new UsingNamespaceMigration(scanner);
            foreach (var (oldNamespace, newNamespace) in EFormidlingNamespaces)
            {
                migration.Migrate(oldNamespace, newNamespace, _allCSharpFilesMatcher);
            }

            return ExitSuccess;
        }
        catch (Exception ex)
        {
            return Fail("Error migrating eFormidling client namespaces", ex);
        }
    }

    /// <summary>
    /// Ports each v8 <c>IServiceTask.Execute(ServiceTaskContext)</c> to a v9 pipeline of one stage.
    /// </summary>
    static int MigrateServiceTaskExecute(CSharpSourceScanner scanner, CancellationToken cancellationToken)
    {
        UpgradeConsole.BeginStep("IServiceTask Execute");
        try
        {
            var result = new ServiceTaskExecuteMigration(scanner).Migrate(cancellationToken);
            return ReportMigrationResult(
                result,
                cleanText: "No v8 service tasks to port",
                cleanStatus: UpgradeMessageStatus.Skip
            );
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Fail("Error porting v8 service tasks", ex);
        }
    }

    /// <summary>
    /// Rewrites the IServiceTask namespace usings across all app C# files.
    /// </summary>
    static async Task<int> MigrateServiceTaskNamespace(CSharpSourceScanner scanner)
    {
        UpgradeConsole.BeginStep("IServiceTask namespace");
        try
        {
            var migration = new UsingNamespaceMigration(scanner);
            migration.Migrate(ServiceTaskOldNamespace, ServiceTaskNewNamespace, _allCSharpFilesMatcher);
            return ExitSuccess;
        }
        catch (Exception ex)
        {
            return Fail("Error migrating IServiceTask namespace", ex);
        }
    }

    /// <summary>
    /// Rewrites the v8 eFormidling registration call to the v9 staged builder.
    /// </summary>
    static async Task<int> MigrateEFormidlingRegistration(CSharpSourceScanner scanner)
    {
        UpgradeConsole.BeginStep("eFormidling registration");
        try
        {
            var result = new EFormidlingRegistrationMigration(scanner).Migrate();
            return ReportMigrationResult(
                result,
                cleanText: "No v8 eFormidling registration in use",
                cleanStatus: UpgradeMessageStatus.Skip
            );
        }
        catch (Exception ex)
        {
            return Fail("Error migrating the eFormidling registration", ex);
        }
    }

    /// <summary>
    /// Moves app implementations of <c>IEFormidlingMetadata.GenerateEFormidlingMetadata</c> and
    /// <c>IEFormidlingReceivers.GetEFormidlingReceivers</c> to the v9 signatures, which take the instance's data
    /// accessor instead of the instance.
    /// </summary>
    static int MigrateEFormidlingHookSignatures(
        CSharpSourceScanner scanner,
        string projectFile,
        CancellationToken cancellationToken
    )
    {
        UpgradeConsole.BeginStep("eFormidling metadata and receivers");
        try
        {
            var migration = new EFormidlingHookSignatureMigration(
                scanner,
                EFormidlingHookSignatureMigration.ProjectEnablesNullableAnnotations(projectFile)
            );
            var result = migration.Migrate(cancellationToken);
            return ReportMigrationResult(
                result,
                cleanText: $"No {string.Join(" or ", EFormidlingHookSignatureMigration.InterfaceNames)} implementations to update",
                cleanStatus: UpgradeMessageStatus.Skip
            );
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Fail("Error migrating the eFormidling metadata and receivers signatures", ex);
        }
    }

    /// <summary>
    /// Adds the new <c>cancellationToken</c> parameter to app implementations of the payment interfaces that
    /// gained one in v9 (<c>IPaymentProcessor</c>, <c>IOrderDetailsCalculator</c>) so they satisfy the interface.
    /// </summary>
    static int MigrateCancellationTokenParameters(CSharpSourceScanner scanner, CancellationToken cancellationToken)
    {
        UpgradeConsole.BeginStep("CancellationToken parameters");
        try
        {
            var result = new CancellationTokenParameterMigration(scanner).Migrate(cancellationToken);
            return ReportMigrationResult(
                result,
                cleanText: $"No {string.Join(" or ", CancellationTokenParameterMigration.InterfaceNames)} implementations to update",
                cleanStatus: UpgradeMessageStatus.Skip
            );
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Fail("Error migrating CancellationToken parameters", ex);
        }
    }

    /// <summary>
    /// Rewrites the Correspondence v9 breaks that have a mechanical, semantics-preserving fix. Runs before
    /// <see cref="CheckRemovedCSharpApis"/> so that whatever it cannot rewrite is reported there instead.
    /// </summary>
    static int MigrateCorrespondenceApis(CSharpSourceScanner scanner, CancellationToken cancellationToken)
    {
        UpgradeConsole.BeginStep("Correspondence APIs");
        try
        {
            var result = new CorrespondenceApiMigration(scanner).Migrate(cancellationToken);

            // Unlike the other auto-fixes, this one can leave work behind: a `WithData` argument whose type
            // cannot be determined from syntax is reported rather than rewritten, and the app will not
            // build until it is resolved.
            return ReportMigrationResult(
                result,
                cleanText: "No removed Correspondence APIs in use",
                cleanStatus: UpgradeMessageStatus.Skip
            );
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Fail("Error migrating Correspondence APIs", ex);
        }
    }

    /// <summary>
    /// Rewrites the mechanical PlatformHttpException breaks. Runs before <see cref="CheckRemovedCSharpApis"/>
    /// so the uses it cannot rewrite are reported there instead.
    /// </summary>
    static async Task<int> MigratePlatformHttpExceptionApis(CSharpSourceScanner scanner)
    {
        UpgradeConsole.BeginStep("PlatformHttpException APIs");
        try
        {
            var result = new PlatformHttpExceptionApiMigration(scanner).Migrate();
            return ReportMigrationResult(
                result,
                cleanText: "No changed PlatformHttpException APIs in use",
                cleanStatus: UpgradeMessageStatus.Skip
            );
        }
        catch (Exception ex)
        {
            return Fail("Error migrating PlatformHttpException APIs", ex);
        }
    }

    /// <summary>
    /// Moves email and SMS orders from the obsolete notification clients to <c>INotificationOrderClient</c>, and
    /// reports every order and reference it leaves behind.
    /// </summary>
    static int MigrateNotificationClients(CSharpSourceScanner scanner)
    {
        UpgradeConsole.BeginStep("Notification clients");
        try
        {
            var result = new NotificationClientMigration(scanner).Migrate();
            return ReportMigrationResult(
                result,
                cleanText: "No obsolete email or SMS notification clients in use",
                cleanStatus: UpgradeMessageStatus.Skip
            );
        }
        catch (Exception ex)
        {
            return Fail("Error migrating notification clients", ex);
        }
    }

    /// <summary>
    /// Moves app implementations of <c>IProcessExclusiveGateway</c> off the three-parameter <c>FilterAsync</c> that v9
    /// removed: adds the <c>IInstanceDataAccessor</c> parameter where it was the app's only implementation, and deletes
    /// it where the app already implements the four-parameter one. Runs before <see cref="MigrateAsyncSuffixApis"/>,
    /// which then renames the method.
    /// </summary>
    static int MigrateExclusiveGatewaySignature(CSharpSourceScanner scanner, CancellationToken cancellationToken)
    {
        UpgradeConsole.BeginStep("IProcessExclusiveGateway signature");
        try
        {
            var result = new ExclusiveGatewaySignatureMigration(scanner).Migrate(cancellationToken);
            return ReportMigrationResult(
                result,
                cleanText: "No IProcessExclusiveGateway implementations to update",
                cleanStatus: UpgradeMessageStatus.Skip
            );
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Fail("Error migrating the IProcessExclusiveGateway signature", ex);
        }
    }

    /// <summary>
    /// Moves pipelines written for an earlier v9 preview to the current API: <c>DefineExecute</c> takes
    /// <c>PipelineBuilder.ServiceTask</c> and composes <c>Stage</c> and <c>ExternalStage</c>, and <c>DefineStart</c>,
    /// <c>DefineEnd</c> and <c>DefineAbandon</c> take <c>PipelineBuilder.Lifecycle</c>, all returning nothing.
    /// </summary>
    static int MigratePreviewPipelines(CSharpSourceScanner scanner, CancellationToken cancellationToken)
    {
        UpgradeConsole.BeginStep("Pipelines from an earlier v9 preview");
        try
        {
            var result = new PreviewPipelineMigration(scanner).Migrate(cancellationToken);
            return ReportMigrationResult(
                result,
                cleanText: "No pipelines from an earlier v9 preview to update",
                cleanStatus: UpgradeMessageStatus.Skip
            );
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Fail("Error migrating pipelines from an earlier v9 preview", ex);
        }
    }

    /// <summary>
    /// Moves app implementations of <c>IProcessTask</c> off the removed <c>Start</c>, <c>End</c> and <c>Abandon</c>:
    /// removes one that does nothing, and gives one that does work a <c>DefineStart</c>, <c>DefineEnd</c> or
    /// <c>DefineAbandon</c> beside it that stops the build until the work is ported to stages. An explicit
    /// implementation of a removed member becomes the type's own method.
    /// </summary>
    static int MigrateProcessTaskLifecycle(CSharpSourceScanner scanner, CancellationToken cancellationToken)
    {
        UpgradeConsole.BeginStep("IProcessTask lifecycle stages");
        try
        {
            var result = new ProcessTaskLifecycleMigration(scanner).Migrate(cancellationToken);
            return ReportMigrationResult(
                result,
                cleanText: "No IProcessTask lifecycle members to update",
                cleanStatus: UpgradeMessageStatus.Skip
            );
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Fail("Error migrating the IProcessTask lifecycle members", ex);
        }
    }

    /// <summary>
    /// Drops the Async suffix from app code using the SDK methods v9 renamed (the options and data list
    /// providers, IProcessExclusiveGateway.Filter, ISecretsClient, ...). Only SDK methods are renamed:
    /// .NET and third-party methods keep their names, and no string literal is touched.
    /// </summary>
    static async Task<int> MigrateAsyncSuffixApis(CSharpSourceScanner scanner)
    {
        UpgradeConsole.BeginStep("Async suffix");
        try
        {
            var result = new AsyncSuffixApiMigration(scanner).Migrate();
            return ReportMigrationResult(
                result,
                cleanText: "No renamed Async SDK methods in use",
                cleanStatus: UpgradeMessageStatus.Skip
            );
        }
        catch (Exception ex)
        {
            return Fail("Error removing the Async suffix from SDK method calls", ex);
        }
    }

    /// <summary>
    /// Removes the arguments v9 dropped: RowRemovalOption from RemoveHiddenData, GetCleanAccessor, RemoveDataField
    /// and RemoveField, reporting other uses of the removed type, and language from IValidationService.
    /// </summary>
    static async Task<int> MigrateRemovedArguments(CSharpSourceScanner scanner)
    {
        UpgradeConsole.BeginStep("Removed arguments");
        try
        {
            var result = new RemovedArgumentMigration(scanner).Migrate();
            return ReportMigrationResult(
                result,
                cleanText: "No removed arguments in use",
                cleanStatus: UpgradeMessageStatus.Skip
            );
        }
        catch (Exception ex)
        {
            return Fail("Error removing the arguments v9 dropped", ex);
        }
    }

    /// <summary>
    /// Renames the misspelled public C# API names that v9 corrected to US English (the
    /// OrganisationNumber and IFileAnalyser families, InstansiationInstance, and friends). Compile-time
    /// names only; the wire spellings are pinned in the SDK and no string literal is touched.
    /// </summary>
    static async Task<int> MigrateMisspelledApis(CSharpSourceScanner scanner)
    {
        UpgradeConsole.BeginStep("Misspelled APIs");
        try
        {
            var result = new MisspelledApiMigration(scanner).Migrate();
            return ReportMigrationResult(
                result,
                cleanText: "No renamed SDK API spellings in use",
                cleanStatus: UpgradeMessageStatus.Skip
            );
        }
        catch (Exception ex)
        {
            return Fail("Error migrating misspelled APIs", ex);
        }
    }

    /// <summary>
    /// Rewrites the mechanical IText/TextClient breaks: a field, parameter or property typed IText is
    /// retyped to IAppResources, and a GetText(..) call reached through it is renamed to GetTexts(..).
    /// A class implementing IText directly, or a direct reference to the concrete TextClient type, is
    /// reported instead - IAppResources is a much larger interface, so there is no mechanical fix.
    /// </summary>
    static async Task<int> MigrateTextService(CSharpSourceScanner scanner)
    {
        UpgradeConsole.BeginStep("IText/TextClient");
        try
        {
            var result = new TextServiceMigration(scanner).Migrate();
            return ReportMigrationResult(
                result,
                cleanText: "No IText/TextClient usages to migrate",
                cleanStatus: UpgradeMessageStatus.Skip
            );
        }
        catch (Exception ex)
        {
            return Fail("Error migrating IText/TextClient", ex);
        }
    }

    /// <summary>
    /// Rewrites usings of the misspelled v8 <c>Features.FileAnalyzis</c> namespace. Runs after
    /// <see cref="MigrateMisspelledApis"/>, which leaves those using directives alone precisely so this
    /// step can merge them with an existing using of the correctly spelled sibling namespace.
    /// </summary>
    static async Task<int> MigrateFileAnalysisNamespace(CSharpSourceScanner scanner)
    {
        UpgradeConsole.BeginStep("FileAnalysis namespace");
        try
        {
            var migration = new UsingNamespaceMigration(scanner);
            migration.Migrate(
                "Altinn.App.Core.Features.FileAnalyzis",
                "Altinn.App.Core.Features.FileAnalysis",
                _allCSharpFilesMatcher
            );
            return ExitSuccess;
        }
        catch (Exception ex)
        {
            return Fail("Error migrating FileAnalysis namespace", ex);
        }
    }

    /// <summary>
    /// Renames the model argument of the IAppResources schema and prefill methods to dataTypeId where a call
    /// passes it by name.
    /// </summary>
    static async Task<int> MigrateAppResourcesParameterNames(CSharpSourceScanner scanner)
    {
        UpgradeConsole.BeginStep("IAppResources parameter names");
        try
        {
            var result = new AppResourcesParameterNameMigration(scanner).Migrate();
            return ReportMigrationResult(
                result,
                cleanText: "No IAppResources calls pass the model parameter by its old name",
                cleanStatus: UpgradeMessageStatus.Skip
            );
        }
        catch (Exception ex)
        {
            return Fail("Error migrating IAppResources parameter names", ex);
        }
    }

    /// <summary>
    /// Removes the IPdfFormatter implementations that cannot change the PDF, with their registrations, so
    /// the removed-API check reports only the ones with logic to port.
    /// </summary>
    static async Task<int> RemoveUnusedPdfFormatters(CSharpSourceScanner scanner)
    {
        UpgradeConsole.BeginStep("Unused IPdfFormatter");
        try
        {
            var result = new UnusedPdfFormatterMigration(scanner).Migrate();
            return ReportMigrationResult(
                result,
                cleanText: "No IPdfFormatter implementations that can be removed safely",
                cleanStatus: UpgradeMessageStatus.Skip
            );
        }
        catch (Exception ex)
        {
            return Fail("Error removing unused IPdfFormatter implementations", ex);
        }
    }

    /// <summary>
    /// Every scenario binds symbols, so without the app's v8 compilation nothing is checked, and the step says so rather
    /// than claiming the app is clean.
    /// </summary>
    static int ApplyKnownScenarios(CSharpSourceScanner scanner)
    {
        UpgradeConsole.BeginStep("Known scenarios");
        if (!scanner.HasSemanticModels)
        {
            UpgradeConsole.Skip("Not checked without the app's v8 compilation");
            return ExitSuccess;
        }

        try
        {
            var result = new KnownScenarioMigration(scanner).Migrate();
            return ReportMigrationResult(
                result,
                cleanText: "No code matches a known scenario",
                cleanStatus: UpgradeMessageStatus.Skip
            );
        }
        catch (Exception ex)
        {
            return Fail("Error applying known scenarios", ex);
        }
    }

    /// <summary>
    /// Reports (never rewrites) app usages of removed/changed v9 C# APIs that require human judgment:
    /// the removed process task event interfaces, the reworked ServiceTaskResult API, legacy eFormidling
    /// code, removed internal engine handler types, the deprecated Correspondence surfaces, and the
    /// IAppResources/IDataClient members whose replacement is asynchronous or reshapes the parameters, and
    /// the service classes that are internal in v9 and must be reached through their interfaces.
    /// </summary>
    /// <remarks>
    /// Internal so the view wiring below is pinned by tests: getting it wrong is either the critical
    /// silent-blindness bug (semantic detectors on the rewritten live view) or self-contradicting
    /// output (syntax detectors on the pristine view re-reporting what a rewriter just fixed).
    /// </remarks>
    /// <summary>
    /// Rewrites awaited IAppMetadata reads to the v9 properties. The old methods survive as obsolete, so a
    /// call this cannot rewrite still compiles and is only advised on.
    /// </summary>
    static async Task<int> MigrateAppMetadataProperties(CSharpSourceScanner scanner)
    {
        UpgradeConsole.BeginStep("IAppMetadata properties");
        try
        {
            var result = new AppMetadataPropertyMigration(scanner).Migrate();
            return ReportMigrationResult(
                result,
                cleanText: "No IAppMetadata method calls in use",
                cleanStatus: UpgradeMessageStatus.Skip
            );
        }
        catch (Exception ex)
        {
            return Fail("Error migrating IAppMetadata calls", ex);
        }
    }

    internal static async Task<int> CheckRemovedCSharpApis(CSharpSourceScanner scanner, string projectFile)
    {
        UpgradeConsole.BeginStep("Removed v9 C# APIs");
        try
        {
            // The semantic-aware detectors bind against the pristine pre-rewrite view - the v8
            // compilation cannot bind names the rewriters already moved toward v9. The syntax-only
            // detectors read the live (rewritten) view, preserving their contract with the rewriters:
            // a usage is either fixed there or reported here, never both.
            var pristineView = scanner.PristineView;

            var result = WarnOnlyDetector.Combine(
                new RemovedTaskEventInterfaceDetector(scanner).Detect(),
                new RemovedProcessEndInterfaceDetector(scanner).Detect(),
                new RemovedAppEventsInterfaceDetector(pristineView).Detect(),
                new RemovedPdfFormatterDetector(scanner).Detect(),
                new RemovedEventsReceiveStackDetector(scanner).Detect(),
                new ServiceTaskResultApiDetector(pristineView, liveView: scanner).Detect(),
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

            return ReportMigrationResult(
                result,
                cleanText: "No removed or changed v9 C# APIs in use",
                cleanStatus: UpgradeMessageStatus.Skip
            );
        }
        catch (Exception ex)
        {
            return Fail("Error checking for removed C# APIs", ex);
        }
    }

    static async Task<int> MigrateLaunchSettings(string projectFile)
    {
        UpgradeConsole.BeginStep("Launch settings");
        try
        {
            if (await LaunchSettingsMigration.Migrate(projectFile))
            {
                UpgradeConsole.Ok("Launch settings migrated");
            }
            else
            {
                UpgradeConsole.Skip("Launch settings already up to date");
            }

            return ExitSuccess;
        }
        catch (Exception ex)
        {
            return Fail("Error migrating launch settings", ex);
        }
    }

    /// <summary>
    /// Reports (never rewrites) the configuration the built-in Maskinporten client was fed in v8 and that v9
    /// no longer reads: the sections the code named through <c>ConfigureMaskinportenClient</c>, the default
    /// <c>MaskinportenSettings</c> section, and objects that look like leftovers of either. Reads
    /// configuration rather than C#, so it runs separately from <see cref="CheckRemovedCSharpApis"/>, but it
    /// takes the section names the C# scan found.
    /// </summary>
    static async Task<int> CheckMaskinportenSettingsSection(CSharpSourceScanner scanner, string projectFolder)
    {
        UpgradeConsole.BeginStep("Maskinporten settings and scopes");
        try
        {
            var boundSections = new MaskinportenClientOverrideDetector(scanner).NamedSections();
            var detector = new MaskinportenSettingsSectionDetector(projectFolder, boundSections);
            var sections = detector.Detect();

            // The inventory reads the scopes out of the very sections the step above tells the developer to
            // delete, so it runs after the detector and takes what it found.
            var inventory = new MaskinportenScopeInventory(
                scanner,
                projectFolder,
                detector.ConfiguredScopes()
            ).Describe();

            var result = new MigrationResult([.. sections.Messages, .. inventory.Messages]);
            return ReportMigrationResult(
                result,
                cleanText: "No obsolete MaskinportenSettings configuration and no Maskinporten scopes found",
                cleanStatus: UpgradeMessageStatus.Skip
            );
        }
        catch (Exception ex)
        {
            return Fail("Error checking the Maskinporten configuration", ex);
        }
    }

    /// <summary>
    /// Reports AppSettings keys in the appsettings files that v9 no longer reads (AppBasePath and the folder and
    /// file name settings). Inert, so a warning; a non-default value is marked since the app's files may then be
    /// somewhere v9 does not look.
    /// </summary>
    static async Task<int> CheckAppSettingsRemovedKeys(string projectFile)
    {
        UpgradeConsole.BeginStep("Removed AppSettings keys");
        try
        {
            var appFolder = Path.GetDirectoryName(projectFile) ?? projectFile;
            var result = new AppSettingsRemovedKeysDetector(appFolder).Detect();
            return ReportMigrationResult(
                result,
                cleanText: "No removed AppSettings keys in the appsettings files",
                cleanStatus: UpgradeMessageStatus.Skip
            );
        }
        catch (Exception ex)
        {
            return Fail("Error checking the appsettings files for removed keys", ex);
        }
    }

    /// <summary>
    /// Removes GeneralSettings:HostName from the appsettings files: the platform and studioctl set it for a v9 app,
    /// so a value in the file only goes stale.
    /// </summary>
    static async Task<int> RemoveGeneralSettingsHostName(string projectFile)
    {
        UpgradeConsole.BeginStep("GeneralSettings host name");
        try
        {
            var appFolder = Path.GetDirectoryName(projectFile) ?? projectFile;
            var result = await GeneralSettingsHostNameMigration.Migrate(appFolder);
            return ReportMigrationResult(
                result,
                cleanText: "No GeneralSettings:HostName in the appsettings files",
                cleanStatus: UpgradeMessageStatus.Skip
            );
        }
        catch (Exception ex)
        {
            return Fail("Error removing GeneralSettings:HostName from the appsettings files", ex);
        }
    }

    /// <summary>
    /// Removes the FeatureManagement:JsonObjectInDataResponse flag from the appsettings files: v9 always returns
    /// validation issues from the data API as JSON.
    /// </summary>
    static async Task<int> RemoveJsonObjectInDataResponseFlag(string projectFile)
    {
        UpgradeConsole.BeginStep("JsonObjectInDataResponse feature flag");
        try
        {
            var appFolder = Path.GetDirectoryName(projectFile) ?? projectFile;
            var result = await JsonObjectInDataResponseMigration.Migrate(appFolder);
            return ReportMigrationResult(
                result,
                cleanText: "No JsonObjectInDataResponse feature flag in the appsettings files",
                cleanStatus: UpgradeMessageStatus.Skip
            );
        }
        catch (Exception ex)
        {
            return Fail("Error removing the JsonObjectInDataResponse feature flag from the appsettings files", ex);
        }
    }

    /// <summary>
    /// Removes AppSettings:EnforceDataTypeTaskId from the appsettings files: v9 always refuses changes through the app
    /// APIs to a data type's data outside the tasks it is bound to.
    /// </summary>
    static async Task<int> RemoveEnforceDataTypeTaskIdSetting(string projectFile)
    {
        UpgradeConsole.BeginStep("EnforceDataTypeTaskId setting");
        try
        {
            var appFolder = Path.GetDirectoryName(projectFile) ?? projectFile;
            var result = await EnforceDataTypeTaskIdMigration.Migrate(appFolder);
            return ReportMigrationResult(
                result,
                cleanText: "No AppSettings:EnforceDataTypeTaskId in the appsettings files",
                cleanStatus: UpgradeMessageStatus.Skip
            );
        }
        catch (Exception ex)
        {
            return Fail("Error removing AppSettings:EnforceDataTypeTaskId from the appsettings files", ex);
        }
    }

    /// <summary>
    /// Reports app files and folders whose names differ only in case from the names v9 reads, since v9 matches
    /// names case-sensitively on every operating system.
    /// </summary>
    static async Task<int> CheckAppFileNameCase(string projectFile)
    {
        UpgradeConsole.BeginStep("App file name casing");
        try
        {
            var appFolder = Path.GetDirectoryName(projectFile) ?? projectFile;
            var result = new AppFileNameCaseDetector(appFolder).Detect();
            return ReportMigrationResult(
                result,
                cleanText: "App file and folder names match the names v9 reads",
                cleanStatus: UpgradeMessageStatus.Skip
            );
        }
        catch (Exception ex)
        {
            return Fail("Error checking the app file names", ex);
        }
    }

    /// <summary>
    /// Rewrites the built-in text-resource keys v9 renamed in app-owned resource.*.json overrides,
    /// so a customized message keeps applying after the upgrade.
    /// </summary>
    static async Task<int> MigrateTextResourceKeys(string projectFolder)
    {
        UpgradeConsole.BeginStep("Renamed text keys");
        try
        {
            return await TextResourceKeyMigration.Migrate(projectFolder);
        }
        catch (Exception ex)
        {
            return Fail("Error migrating renamed text-resource keys", ex);
        }
    }

    /// <summary>
    /// Moves text keys that app code sets as a validation issue's Description to CustomTextKey, since the v9 form
    /// shows the description as text, and removes a Description that repeats CustomTextKey, in ValidationIssue
    /// initializers and GenericFormDataValidator.CreateValidationIssue calls.
    /// </summary>
    static async Task<int> MigrateValidationDescriptionTextKeys(CSharpSourceScanner scanner, string projectFolder)
    {
        UpgradeConsole.BeginStep("Validation issue text keys");
        try
        {
            var textIds = await AppTextResources.ReadIds(projectFolder);
            var renamedTextIds = TextResourceKeyMigration.KeyRenames.ToDictionary(
                rename => rename.Old,
                rename => rename.New,
                StringComparer.Ordinal
            );
            var initializers = new ValidationDescriptionTextKeyMigration(scanner, textIds, renamedTextIds).Migrate();
            var calls = new CreateValidationIssueDescriptionMigration(scanner).Migrate();
            return ReportMigrationResult(
                new MigrationResult([.. initializers.Messages, .. calls.Messages]),
                cleanText: "No validation issue sets Description to a text key or next to CustomTextKey",
                cleanStatus: UpgradeMessageStatus.Skip
            );
        }
        catch (Exception ex)
        {
            return Fail("Error moving validation issue text keys to CustomTextKey", ex);
        }
    }

    static async Task<int> MigrateRequiredIndicatorTexts(string projectFolder)
    {
        UpgradeConsole.BeginStep("Required field marker texts");
        try
        {
            var result = await RequiredIndicatorTextMigration.Migrate(projectFolder);
            foreach (var warning in result.Warnings)
            {
                UpgradeConsole.Warning(warning);
            }

            if (result.Warnings.Count == 0)
            {
                UpgradeConsole.Skip("No overrides of form_filler.required_label found");
            }

            return ExitSuccess;
        }
        catch (Exception ex)
        {
            return Fail("Error migrating required field marker texts", ex);
        }
    }

    /// <summary>
    /// Removes <c>labelSettings.optionalIndicator: true</c> from layouts, which is the default in v9, and
    /// tells the developer about the new default markers for required and optional fields.
    /// </summary>
    static async Task<int> MigrateOptionalIndicatorSettings(string projectFolder)
    {
        UpgradeConsole.BeginStep("Required and optional field markers");
        try
        {
            var result = await OptionalIndicatorLayoutMigration.Migrate(projectFolder);
            foreach (var warning in result.Warnings)
            {
                UpgradeConsole.Warning(warning);
            }

            if (result.PropertiesRemoved > 0)
            {
                UpgradeConsole.Ok(
                    $"Removed {result.PropertiesRemoved} redundant labelSettings.optionalIndicator setting(s) from {result.FilesChanged} layout file(s)"
                );
            }
            else if (result.Warnings.Count == 0)
            {
                UpgradeConsole.Skip("No redundant labelSettings.optionalIndicator settings found");
            }

            UpgradeConsole.Info(
                "Following Designsystemet, required fields are now marked with a 'Må fylles ut' tag instead of '*', "
                    + "and fields that are not required are marked 'Valgfritt' by default. Set "
                    + "labelSettings.optionalIndicator to false on a component to hide the optional marker, and "
                    + "\"requiredIndicatorStyle\": \"asterisk\" in App/ui/Settings.json to mark required fields with '*'."
            );

            return ExitSuccess;
        }
        catch (Exception ex)
        {
            return Fail("Error migrating required and optional field marker settings", ex);
        }
    }

    private static string ValidateConversionRoot(string projectFolder, string? studioRoot)
    {
        if (string.IsNullOrWhiteSpace(studioRoot))
            throw new InvalidOperationException("studioRoot is required when convertPackageReferences is enabled");
        var root = Path.GetFullPath(studioRoot);
        if (!Directory.Exists(Path.Combine(root, "src", "App")))
            throw new InvalidOperationException($"studioRoot does not contain src/App: {root}");
        if (!IsSubPathOf(root, projectFolder))
            throw new InvalidOperationException(
                "convertPackageReferences is only valid for apps inside the Altinn Studio repo root"
            );
        return root;
    }

    static bool IsSubPathOf(string parentPath, string childPath)
    {
        var relative = Path.GetRelativePath(parentPath, childPath);
        return relative == "."
            || (!relative.StartsWith("..", StringComparison.Ordinal) && !Path.IsPathRooted(relative));
    }

    /// <summary>
    /// Applies every layout migration to one in-memory view, converts conditional rules last, and
    /// writes each changed layout once. Failed rule placeholders therefore cannot block another
    /// structured layout migration.
    /// </summary>
    static async Task<RuleMigrationOutcome> MigrateLayouts(string projectFolder)
    {
        UpgradeConsole.BeginStep("Layout files");
        try
        {
            var workspace = await LayoutMigrationWorkspace.Load(projectFolder);
            if (workspace is null)
            {
                UpgradeConsole.Skip("No UI directory found");
                return new RuleMigrationOutcome(ExitSuccess, new HashSet<string>(StringComparer.Ordinal));
            }

            OrganizationLookupLayoutMigration.Apply(workspace);
            CamelCaseLayoutPropertyMigration.Apply(workspace);
            DatepickerTimeStampMigrator.Apply(workspace);
            HeadingLayoutMigration.Apply(workspace);
            FileUploadWithTagLayoutMigration.Apply(workspace);
            var formPropertiesResult = ComponentFormPropertiesMigration.Apply(workspace);
            DatepickerFormatMigration.Apply(workspace);
            GridXlMigration.Apply(workspace);
            var saveWhileTypingWarning = SaveWhileTypingMigration.Apply(workspace);
            ShowBackButtonMigrator.Apply(workspace);
            InvalidValidationMaskMigration.Apply(workspace);

            var messages = new List<UpgradeMessage>();
            messages.AddRange(formPropertiesResult.Messages.Messages);
            if (saveWhileTypingWarning is not null)
                messages.Warn(saveWhileTypingWarning);
            foreach (var issue in workspace.Conflicts)
                messages.Todo($"{issue.FilePath}: {issue.Reason} Resolve the conflicting bindings before rerunning.");
            var deprecatedResult = new DeprecatedLayoutPropertiesMigrator(projectFolder).Apply(workspace);
            messages.WarnRange(deprecatedResult.Warnings);
            if (deprecatedResult.ManualActionRequired)
            {
                messages.Todo(
                    "Some layout properties removed in v9 could not be converted automatically. Review the warnings above."
                );
            }

            var converter = new ConditionalRenderingConverter(projectFolder, workspace);
            var stats = converter.ConvertAllLayoutSets();
            messages.AddRange(converter.MigrationResult.Messages);

            var layoutSetsToKeep = converter.LayoutSetsRequiringManualWork.ToHashSet(StringComparer.Ordinal);
            foreach (var issue in workspace.Conflicts)
                layoutSetsToKeep.Add(LayoutSetNameFor(issue.FilePath));
            foreach (var path in deprecatedResult.FilesRequiringManualWork)
                layoutSetsToKeep.Add(LayoutSetNameFor(path));
            foreach (var path in workspace.ManualConversionFiles)
            {
                var layoutsDirectory = Path.GetDirectoryName(path);
                var layoutSet = layoutsDirectory is null
                    ? "<unknown>"
                    : Directory.GetParent(layoutsDirectory)?.Name ?? "<unknown>";
                layoutSetsToKeep.Add(layoutSet);
                messages.Todo(
                    $"{path} still contains a MANUAL CONVERSION REQUIRED marker. Replace it with a valid hidden "
                        + "expression and remove the corresponding rule from RuleConfiguration.json before rerunning."
                );
            }

            foreach (var issue in workspace.UnreadableFiles)
            {
                layoutSetsToKeep.Add(LayoutSetNameFor(issue.FilePath));
                messages.Todo($"{issue.FilePath} was left untouched: {issue.Reason}");
            }

            await workspace.Save();

            var changedFiles = workspace.Documents.Count(static document => document.IsModified);
            if (changedFiles > 0)
            {
                UpgradeConsole.Ok($"Applied v9 layout changes across {changedFiles} layout file(s)");
            }
            if (stats.TotalRules > 0)
                UpgradeConsole.Ok(
                    $"Converted {stats.SuccessfulConversions} of {stats.TotalRules} conditional rendering rule(s)"
                );

            foreach (var message in messages)
                UpgradeConsole.Message(message.Status, message.Text);

            if (changedFiles == 0 && stats.TotalRules == 0 && messages.Count == 0)
                UpgradeConsole.Skip("No v9 layout changes found");

            var exitCode = messages.Any(static message => message.Status == UpgradeMessageStatus.Todo)
                ? ExitManualActionRequired
                : ExitSuccess;
            return new RuleMigrationOutcome(exitCode, layoutSetsToKeep);
        }
        catch (Exception ex)
        {
            return new RuleMigrationOutcome(
                Fail("Error migrating layout files", ex),
                new HashSet<string>(StringComparer.Ordinal),
                CanCleanUp: false
            );
        }
    }

    private static string LayoutSetNameFor(string layoutFile)
    {
        var layoutsDirectory = Path.GetDirectoryName(layoutFile);
        return layoutsDirectory is null ? "<unknown>" : Directory.GetParent(layoutsDirectory)?.Name ?? "<unknown>";
    }

    /// <summary>
    /// Job 4: Generate data processors for data processing rules
    /// </summary>
    static async Task<RuleMigrationOutcome> GenerateDataProcessors(string projectFolder)
    {
        UpgradeConsole.BeginStep("Calculations and data processors");
        try
        {
            var uiPath = Path.Combine(projectFolder, "App", "ui");
            if (!Directory.Exists(uiPath))
            {
                uiPath = Path.Combine(projectFolder, "ui");
                if (!Directory.Exists(uiPath))
                {
                    UpgradeConsole.Skip("No UI directory found, skipping data processor generation");
                    return new RuleMigrationOutcome(ExitSuccess, new HashSet<string>(StringComparer.Ordinal));
                }
            }

            var expressions = CalculationMigration.Migrate(projectFolder);
            var expressionCount = expressions.ConvertedRules.Values.Sum(rules => rules.Count);
            if (expressionCount > 0)
                UpgradeConsole.Ok($"Converted {expressionCount} calculation(s) to data model expressions");
            foreach (var reason in expressions.FallbackReasons)
                UpgradeConsole.WriteLine($"[Expression conversion skipped] {reason}");

            var layoutSetDirectories = Directory.GetDirectories(uiPath);
            var collidingProcessorNames = layoutSetDirectories
                .Where(directory =>
                {
                    var layout = Path.GetFileName(directory);
                    var existingProcessor = File.Exists(
                        Path.Combine(
                            projectFolder,
                            "App",
                            "logic",
                            "ConvertedLegacyRules",
                            CSharpCodeGenerator.ProcessorClassName(layout) + ".cs"
                        )
                    );
                    var configPath = Path.Combine(directory, "RuleConfiguration.json");
                    if (!File.Exists(configPath))
                        return existingProcessor;
                    var config = new RuleConfigurationParser(configPath);
                    config.Parse();
                    expressions.ConvertedRules.TryGetValue(layout, out var converted);
                    expressions.ManualRules.TryGetValue(layout, out var manual);
                    return config
                            .GetDataProcessingRules()
                            .Keys.Any(id => converted?.Contains(id) != true && manual?.Contains(id) != true)
                        || existingProcessor;
                })
                .GroupBy(
                    directory => CSharpCodeGenerator.ProcessorClassName(Path.GetFileName(directory)),
                    StringComparer.OrdinalIgnoreCase
                )
                .Where(group => group.Count() > 1)
                .Select(group => group.Key)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var totalProcessed = 0;
            var generationFailed = false;
            var messages = new List<UpgradeMessage>();
            var layoutSetsToKeep = new HashSet<string>(StringComparer.Ordinal);

            foreach (var layoutSetPath in layoutSetDirectories)
            {
                var layoutSetName = Path.GetFileName(layoutSetPath);
                var ruleConfigPath = Path.Combine(layoutSetPath, "RuleConfiguration.json");

                if (!File.Exists(ruleConfigPath))
                {
                    continue;
                }

                // Parse rule configuration
                var configParser = new RuleConfigurationParser(ruleConfigPath);
                configParser.Parse();
                var dataProcessingRules = configParser.GetDataProcessingRules();

                if (dataProcessingRules.Count == 0)
                {
                    continue;
                }

                if (expressions.ConvertedRules.TryGetValue(layoutSetName, out var converted))
                    dataProcessingRules = dataProcessingRules
                        .Where(rule => !converted.Contains(rule.Key))
                        .ToDictionary();
                if (expressions.ManualRules.TryGetValue(layoutSetName, out var manual))
                {
                    layoutSetsToKeep.Add(layoutSetName);
                    messages.Todo(
                        $"Layout set '{layoutSetName}': {manual.Count} calculation(s) conflict with existing expressions. Resolve the conflict before migrating these rules."
                    );
                    dataProcessingRules = dataProcessingRules.Where(rule => !manual.Contains(rule.Key)).ToDictionary();
                }
                if (dataProcessingRules.Count == 0)
                {
                    totalProcessed++;
                    continue;
                }

                // Parse JavaScript handler
                var ruleHandlerPath = Path.Combine(layoutSetPath, "RuleHandler.js");
                if (!File.Exists(ruleHandlerPath))
                {
                    messages.Todo(
                        $"Layout set '{layoutSetName}': RuleHandler.js was not found, so data processing rules "
                            + "could not be converted. Restore the handler or migrate the rules manually."
                    );
                    layoutSetsToKeep.Add(layoutSetName);
                    continue;
                }

                var jsParser = new RuleHandlerParser(ruleHandlerPath);
                jsParser.Parse();

                // Resolve data model
                var dataModelResolver = new DataModelResolver(projectFolder);
                dataModelResolver.LoadConfiguration();
                var dataModelInfo = dataModelResolver.GetDataModelInfo(layoutSetName);

                if (dataModelInfo == null)
                {
                    messages.Todo(
                        $"Layout set '{layoutSetName}': the data model could not be resolved, so data processing "
                            + "rules were kept for manual migration."
                    );
                    layoutSetsToKeep.Add(layoutSetName);
                    continue;
                }

                // Initialize type resolver
                var typeResolver = new DataModelTypeResolver(projectFolder);
                var typeResolverLoaded = typeResolver.LoadDataModelType(dataModelInfo);

                // Generate C# code
                if (collidingProcessorNames.Contains(CSharpCodeGenerator.ProcessorClassName(layoutSetName)))
                {
                    messages.Todo(
                        $"Layout set '{layoutSetName}': generated processor name collides with another layout set. Keep its calculation rules for manual conversion."
                    );
                    layoutSetsToKeep.Add(layoutSetName);
                    continue;
                }
                var generator = new CSharpCodeGenerator(
                    layoutSetName,
                    dataModelInfo,
                    dataProcessingRules,
                    jsParser,
                    typeResolverLoaded ? typeResolver : null
                );
                var generationResult = generator.Generate();

                if (
                    !generationResult.Success
                    || generationResult.GeneratedCode == null
                    || generationResult.ClassName == null
                )
                {
                    UpgradeConsole.Failed($"Failed to generate data processor for layout set '{layoutSetName}'");
                    foreach (var error in generationResult.Errors)
                    {
                        UpgradeConsole.Failed(error);
                    }

                    generationFailed = true;
                    layoutSetsToKeep.Add(layoutSetName);
                    continue;
                }

                // Write the file
                var fileWriter = new DataProcessorFileWriter(projectFolder);
                var filePath = fileWriter.WriteDataProcessor(
                    generationResult.ClassName,
                    generationResult.GeneratedCode
                );
                UpgradeConsole.Ok($"Generated data processor: {filePath}");

                // Register in Program.cs
                var programUpdater = new ProgramCsUpdater(projectFolder);
                if (!programUpdater.RegisterDataProcessor(generationResult.ClassName))
                {
                    layoutSetsToKeep.Add(layoutSetName);
                    messages.Todo(
                        $"Layout set '{layoutSetName}': register {generationResult.ClassName} as an "
                            + "IDataProcessor before the app's existing data processors in Program.cs."
                    );
                }

                if (generationResult.FailedConversions > 0)
                {
                    messages.Todo(
                        $"Layout set '{layoutSetName}': {generationResult.FailedConversions} of "
                            + $"{generationResult.TotalRules} data processing rule(s) need manual conversion in the generated C# file."
                    );
                    layoutSetsToKeep.Add(layoutSetName);
                }

                totalProcessed++;
            }

            if (totalProcessed == 0 && !generationFailed)
            {
                UpgradeConsole.Skip("No data processing rules found to convert");
            }

            foreach (var message in messages)
                UpgradeConsole.Message(message.Status, message.Text);

            var exitCode = ExitSuccess;
            if (generationFailed)
                exitCode = ExitError;
            else if (messages.Any(static message => message.Status == UpgradeMessageStatus.Todo))
                exitCode = ExitManualActionRequired;
            return new RuleMigrationOutcome(exitCode, layoutSetsToKeep);
        }
        catch (Exception ex)
        {
            return new RuleMigrationOutcome(
                Fail("Error generating data processors", ex),
                new HashSet<string>(StringComparer.Ordinal),
                CanCleanUp: false
            );
        }
    }

    /// <summary>
    /// Job 5: Cleanup legacy rule files after conversion
    /// </summary>
    static async Task<int> CleanupLegacyRuleFiles(string projectFolder, IReadOnlySet<string> layoutSetsToKeep)
    {
        UpgradeConsole.BeginStep("Legacy rule files");
        try
        {
            var cleanup = new LegacyRuleFileCleanup(projectFolder);
            var stats = cleanup.CleanupAllLayoutSets(layoutSetsToKeep);

            if (stats.Errors > 0)
                return Fail($"Failed to delete {stats.Errors} legacy rule file(s)");

            if (stats.RuleConfigFilesDeleted == 0 && stats.RuleHandlerFilesDeleted == 0)
            {
                if (stats.LayoutSetsKept == 0)
                {
                    UpgradeConsole.Skip("No legacy rule files found to cleanup");
                    return ExitSuccess;
                }

                UpgradeConsole.Todo(
                    $"Kept legacy rule files in {stats.LayoutSetsKept} layout set(s) that still need manual work."
                );
                return ExitManualActionRequired;
            }

            UpgradeConsole.Ok($"Deleted {stats.RuleConfigFilesDeleted} RuleConfiguration.json files");
            UpgradeConsole.Ok($"Deleted {stats.RuleHandlerFilesDeleted} RuleHandler.js files");
            if (stats.LayoutSetsKept > 0)
                UpgradeConsole.Todo(
                    $"Kept legacy rule files in {stats.LayoutSetsKept} layout set(s) that still need manual work."
                );

            return stats.LayoutSetsKept > 0 ? ExitManualActionRequired : ExitSuccess;
        }
        catch (Exception ex)
        {
            return Fail("Error cleaning up legacy rule files", ex);
        }
    }

    /// <summary>
    /// Job 6: Migrate layout-sets.json to task-folder based UI settings
    /// </summary>
    static async Task<int> MigrateLayoutSetsToTaskUi(
        string projectFolder,
        IReadOnlySet<string> layoutSetsRequiringManualWork
    )
    {
        UpgradeConsole.BeginStep("Task-folder UI settings");
        try
        {
            var uiPath = Path.Combine(projectFolder, "App", "ui");
            if (!Directory.Exists(uiPath))
                uiPath = Path.Combine(projectFolder, "ui");
            if (layoutSetsRequiringManualWork.Count > 0 && File.Exists(Path.Combine(uiPath, "layout-sets.json")))
            {
                UpgradeConsole.Todo(
                    "Kept layout-sets.json and its folders because layouts or legacy rules still need manual work in: "
                        + string.Join(", ", layoutSetsRequiringManualWork.Order(StringComparer.Ordinal))
                        + ". Resolve the reported TODOs before rerunning the upgrade."
                );
                return ExitManualActionRequired;
            }

            var migrator = new LayoutSetsToTaskUiMigrator(projectFolder);
            var result = migrator.Migrate();

            if (!result.LayoutSetsDeleted)
            {
                foreach (var todo in result.Todos)
                    UpgradeConsole.Todo(todo);
                if (result.Todos.Count > 0)
                    return ExitManualActionRequired;

                UpgradeConsole.Skip("No layout-sets.json found, skipping migration");
                return ExitSuccess;
            }

            foreach (var todo in result.Todos)
            {
                UpgradeConsole.Todo(todo);
            }

            UpgradeConsole.Ok($"Migrated {result.MigratedFolderCount} UI folder(s)");
            UpgradeConsole.Ok(
                $"Folder operations: {result.RenamedFolderCount} renamed, {result.CopiedFolderCount} copied, {result.DeletedSourceFolderCount} deleted source folder(s)"
            );
            if (result.MigratedGlobalSettings)
            {
                UpgradeConsole.Ok("Migrated global uiSettings to App/ui/Settings.json");
            }

            return ExitSuccess;
        }
        catch (Exception ex)
        {
            return Fail("Error migrating layout-sets.json", ex);
        }
    }

    /// <summary>
    /// Rewrites each subform PDF task to name the subform's UI folder in subformUiFolder, and removes the Subform
    /// component copy from the task's own UI folder.
    /// </summary>
    static async Task<int> MigrateSubformPdfConfig(string projectFolder)
    {
        UpgradeConsole.BeginStep("Subform PDF tasks");
        try
        {
            var result = await SubformPdfConfigMigration.Migrate(projectFolder);
            return ReportMigrationResult(
                result,
                cleanText: "No subform PDF tasks to migrate",
                cleanStatus: UpgradeMessageStatus.Skip
            );
        }
        catch (Exception ex)
        {
            return Fail("Error migrating subform PDF tasks", ex);
        }
    }

    static async Task<int> MigrateInvalidValidationMasks(string projectFolder)
    {
        UpgradeConsole.BeginStep("Invalid input validation lists");
        try
        {
            return await InvalidValidationMaskMigration.MigrateSettings(projectFolder);
        }
        catch (Exception ex)
        {
            return Fail("Error migrating Invalid input validation lists", ex);
        }
    }

    /// <summary>
    /// Job 7: Migrate Index.cshtml to assets.json configuration
    /// </summary>
    static async Task<int> MigrateIndexCshtml(string projectFolder)
    {
        UpgradeConsole.BeginStep("Index.cshtml");
        try
        {
            var migrator = new IndexCshtmlMigrator(projectFolder);
            return await migrator.Migrate();
        }
        catch (Exception ex)
        {
            return Fail("Error migrating Index.cshtml", ex);
        }
    }

    /// <summary>
    /// Removes the page Altinn Studio generated and empty pages from each service task's UI folder, and a folder
    /// left with nothing the app reads, and reports the other pages the folders list, which v9 shows while the task
    /// runs.
    /// </summary>
    static async Task<int> MigrateServiceTaskPages(string projectFolder)
    {
        UpgradeConsole.BeginStep("Service task pages");
        try
        {
            var result = await ServiceTaskPageMigration.Migrate(projectFolder);
            return ReportMigrationResult(
                result,
                cleanText: "No service task lists a page",
                cleanStatus: UpgradeMessageStatus.Skip
            );
        }
        catch (Exception ex)
        {
            return Fail("Error checking the pages of service tasks", ex);
        }
    }

    /// <summary>
    /// Replaces the taskId of the data types in applicationmetadata.json with taskIds, the only task binding v9 reads.
    /// </summary>
    static async Task<int> MigrateDataTypeTaskIds(string projectFolder)
    {
        UpgradeConsole.BeginStep("Data type taskIds");
        try
        {
            var result = await DataTypeTaskIdsMigration.Migrate(projectFolder);
            return ReportMigrationResult(
                result,
                cleanText: "No data type has a taskId",
                cleanStatus: UpgradeMessageStatus.Skip
            );
        }
        catch (Exception ex)
        {
            return Fail("Error replacing taskId with taskIds in applicationmetadata.json", ex);
        }
    }

    /// <summary>
    /// Changes the bpmn:task elements that carry a built-in service task type into the bpmn:serviceTask elements
    /// v9 requires for them.
    /// </summary>
    static async Task<int> MigrateServiceTaskElements(string projectFolder)
    {
        UpgradeConsole.BeginStep("Service task elements");
        try
        {
            var result = await ServiceTaskElementMigration.Migrate(projectFolder);
            return ReportMigrationResult(
                result,
                cleanText: "No built-in service task type on a bpmn:task element",
                cleanStatus: UpgradeMessageStatus.Skip
            );
        }
        catch (Exception ex)
        {
            return Fail("Error changing service task elements", ex);
        }
    }

    /// <summary>
    /// Job 8: Migrate the deprecated enablePdfCreation flag to 'pdf' service tasks
    /// </summary>
    static async Task<int> MigratePdfServiceTasks(string projectFolder, CSharpSourceScanner scanner)
    {
        UpgradeConsole.BeginStep("PDF service tasks");
        try
        {
            var migrator = new PdfServiceTaskMigration.PdfServiceTaskMigrator(projectFolder, scanner.PristineView);
            var result = await migrator.Migrate();
            // Phrased as an end state, not an action: this migrator reports no warnings both when it
            // migrated cleanly and when there was nothing to migrate, and MigrationResult cannot tell the
            // two apart.
            return ReportMigrationResult(result, cleanText: "No enablePdfCreation flags remain");
        }
        catch (Exception ex)
        {
            return Fail("Error migrating PDF service tasks", ex);
        }
    }

    /// <summary>
    /// Job 9: Ensure the policy grants the service owner the process-transition rights the v9 workflow
    /// engine needs (it persists transitions to Storage out-of-band as the service owner)
    /// </summary>
    static async Task<int> MigrateServiceOwnerPolicy(string projectFolder)
    {
        UpgradeConsole.BeginStep("Service-owner policy");
        try
        {
            var migrator = new PolicyMigration.ServiceOwnerPolicyMigrator(projectFolder);
            var result = await migrator.Migrate();
            return ReportMigrationResult(
                result,
                cleanText: "policy.xml already grants the service owner the required process-transition rights"
            );
        }
        catch (Exception ex)
        {
            return Fail("Error migrating service-owner policy", ex);
        }
    }

    /// <summary>
    /// Job 10: Migrate the deprecated eFormidling block in applicationmetadata.json to an eFormidling
    /// process service task
    /// </summary>
    static async Task<int> MigrateEFormidlingServiceTasks(string projectFolder)
    {
        UpgradeConsole.BeginStep("eFormidling service tasks");
        try
        {
            var migrator = new EFormidlingServiceTaskMigration.EFormidlingServiceTaskMigrator(projectFolder);
            var result = await migrator.Migrate();
            return ReportMigrationResult(result, cleanText: "No legacy eFormidling configuration remains");
        }
        catch (Exception ex)
        {
            return Fail("Error migrating eFormidling service tasks", ex);
        }
    }

    /// <summary>
    /// Job 11: give users read/write on the PDF and eFormidling service tasks jobs 8 and 10 insert, where
    /// the policy grants them those actions only in the task each service task follows. Runs after both,
    /// so it sees every service task they insert.
    /// </summary>
    static async Task<int> MigrateInsertedServiceTaskPolicy(string projectFolder)
    {
        UpgradeConsole.BeginStep("User access to inserted service tasks");
        try
        {
            var migrator = new PolicyMigration.InsertedServiceTaskPolicyMigrator(projectFolder);
            var result = await migrator.Migrate();
            return ReportMigrationResult(
                result,
                cleanText: "No user rule needs extending to the inserted service tasks"
            );
        }
        catch (Exception ex)
        {
            return Fail("Error extending user rules to the inserted service tasks", ex);
        }
    }

    /// <summary>
    /// Removes a gateway that routes on gatewayAction right after a pdf, subformPdf or eFormidling task, where the
    /// action is always null in v9, when it only has a reject branch and one other.
    /// </summary>
    static async Task<int> RemoveGatewayActionGateways(string projectFolder)
    {
        UpgradeConsole.BeginStep("Gateways after service tasks");
        try
        {
            var result = await ProcessRewiring.GatewayActionGatewayMigration.Migrate(projectFolder);
            return ReportMigrationResult(
                result,
                cleanText: "No gateway routes on gatewayAction after a pdf, subformPdf or eFormidling task"
            );
        }
        catch (Exception ex)
        {
            return Fail("Error checking the gateways after service tasks", ex);
        }
    }

    /// <summary>
    /// Removes the feedback task after a Fiks Arkiv task, in the shape Altinn Studio's template made, where v9 would
    /// hold instances for good. The feedback task step reports the ones left.
    /// </summary>
    static async Task<int> RemoveFeedbackTasksAfterFiksArkiv(string projectFolder)
    {
        UpgradeConsole.BeginStep("Feedback tasks after Fiks Arkiv");
        try
        {
            var result = await ProcessRewiring.FiksArkivFeedbackTaskMigration.Migrate(projectFolder);
            return ReportMigrationResult(
                result,
                cleanText: "No feedback task to remove after a Fiks Arkiv task",
                cleanStatus: UpgradeMessageStatus.Skip
            );
        }
        catch (Exception ex)
        {
            return Fail("Error removing feedback tasks after Fiks Arkiv tasks", ex);
        }
    }

    /// <summary>
    /// Job 12: warn about feedback tasks: those behind service tasks are a v8 waiting pattern the v9
    /// implicit waiting step makes redundant, and an instance waiting in one for a receipt at the first
    /// v9 deploy won't move on. Advisory only (never rewrites the process); runs after
    /// the PDF/eFormidling migrations so service tasks they insert are included in the analysis.
    /// </summary>
    static async Task<int> WarnFeedbackTasksBehindServiceTasks(string projectFolder)
    {
        UpgradeConsole.BeginStep("Feedback tasks");
        try
        {
            var advisor = new ProcessAdvisories.FeedbackAfterServiceTaskAdvisor(projectFolder);
            var result = advisor.Analyze();
            return ReportMigrationResult(
                result,
                cleanText: "No feedback tasks found",
                cleanStatus: UpgradeMessageStatus.Skip
            );
        }
        catch (Exception ex)
        {
            return Fail("Error checking feedback tasks", ex);
        }
    }

    /// <summary>
    /// Names the custom task types in the process, whose type strings instances started under v8 rely on. Advisory
    /// only.
    /// </summary>
    static async Task<int> WarnCustomTaskTypes(string projectFolder)
    {
        UpgradeConsole.BeginStep("Custom task types");
        try
        {
            var result = await ProcessAdvisories.CustomTaskTypeAdvisor.Analyze(projectFolder);
            return ReportMigrationResult(
                result,
                cleanText: "No custom task types in the process",
                cleanStatus: UpgradeMessageStatus.Skip
            );
        }
        catch (Exception ex)
        {
            return Fail("Error checking for custom task types", ex);
        }
    }

    private static async Task<int> CheckNavigationValidation(string projectFolder)
    {
        UpgradeConsole.BeginStep("Navigation validation");
        try
        {
            var result = await new NavigationValidationAdvisor(projectFolder).Analyze();
            return ReportMigrationResult(
                result,
                cleanText: "No navigation validation changes need review",
                cleanStatus: UpgradeMessageStatus.Skip
            );
        }
        catch (Exception exception)
        {
            return Fail("Error checking navigation validation", exception);
        }
    }

    /// <summary>
    /// Set onProcessEnd.confirm in applicationmetadata.json for an app whose eFormidling or Fiks Arkiv task
    /// confirmed its instances as complete in v8; the v9 tasks never do.
    /// </summary>
    static async Task<int> MigrateOnProcessEndConfirm(string projectFolder)
    {
        UpgradeConsole.BeginStep("Confirmation at process end");
        try
        {
            var result = await OnProcessEndConfirmMigration.Migrate(projectFolder);
            return ReportMigrationResult(
                result,
                cleanText: "No eFormidling or Fiks Arkiv task confirmed instances in v8",
                cleanStatus: UpgradeMessageStatus.Skip
            );
        }
        catch (Exception ex)
        {
            return Fail("Error setting onProcessEnd.confirm", ex);
        }
    }

    /// <summary>
    /// Sets AppSettings:RemoveHiddenData to false when the app has not chosen a value and its layouts can
    /// hide bound data, keeping the v8 behavior. Runs after every step that converts, moves or removes
    /// layouts, so it judges and names the files v9 reads.
    /// </summary>
    static async Task<int> MigrateRemoveHiddenDataSetting(string projectFolder, string projectFile)
    {
        UpgradeConsole.BeginStep("Hidden data removal");
        try
        {
            var appFolder = Path.GetDirectoryName(projectFile) ?? projectFile;
            var result = await RemoveHiddenDataSettingMigration.Migrate(projectFolder, appFolder);
            return ReportMigrationResult(
                result,
                cleanText: "No hidden fields hold data, or RemoveHiddenData is already set",
                cleanStatus: UpgradeMessageStatus.Skip
            );
        }
        catch (Exception ex)
        {
            return Fail("Error setting RemoveHiddenData", ex);
        }
    }

    /// <summary>
    /// Job 13: remove the Fiks Arkiv moveToNextTask and markInstanceComplete settings v9 no longer has (a
    /// concluded Fiks Arkiv task always moves the process on, and never confirms the instance), say what
    /// changes where moveToNextTask was false, and point out a Fiks Arkiv task not followed by the exclusive
    /// gateway the v9 app requires at startup.
    /// </summary>
    static async Task<int> MigrateFiksArkivSettings(string projectFolder)
    {
        UpgradeConsole.BeginStep("Fiks Arkiv settings");
        try
        {
            var migrator = new FiksArkivSettingsMigration.FiksArkivSettingsMigrator(projectFolder);
            var result = await migrator.Migrate();
            return ReportMigrationResult(
                result,
                cleanText: "No Fiks Arkiv settings to migrate",
                cleanStatus: UpgradeMessageStatus.Skip
            );
        }
        catch (Exception ex)
        {
            return Fail("Error migrating Fiks Arkiv settings", ex);
        }
    }

    /// <summary>
    /// Job 14: rename the misspelled allowedContributers property on the data types in applicationmetadata.json
    /// to allowedContributors, the only spelling the application metadata schema accepts.
    /// </summary>
    static async Task<int> MigrateAllowedContributors(string projectFolder)
    {
        UpgradeConsole.BeginStep("allowedContributors spelling");
        try
        {
            var result = await AllowedContributorsMigration.Migrate(projectFolder);
            return ReportMigrationResult(
                result,
                cleanText: "No allowedContributers to rename",
                cleanStatus: UpgradeMessageStatus.Skip
            );
        }
        catch (Exception ex)
        {
            return Fail("Error renaming allowedContributers", ex);
        }
    }

    /// <summary>
    /// Job 15: let the data types the v9 app stores generated files in (a payment receipt, a signing PDF, signee
    /// states, ref-data-as-pdf) accept the content types of those files. v9 refuses a file whose content type a
    /// data type's allowedContentTypes leaves out; v8 did not check.
    /// </summary>
    static async Task<int> MigrateGeneratedFileContentTypes(string projectFolder)
    {
        UpgradeConsole.BeginStep("Content types for generated files");
        try
        {
            var result = await GeneratedFileContentTypesMigration.Migrate(projectFolder);
            return ReportMigrationResult(
                result,
                cleanText: "The data types for generated files accept their content types",
                cleanStatus: UpgradeMessageStatus.Skip
            );
        }
        catch (Exception ex)
        {
            return Fail("Error adding content types for generated files", ex);
        }
    }

    /// <summary>
    /// Job 16: convert calculations keyed by field in models/*.calculation.json to the list v9 reads. A file whose
    /// conversion would not load in v9 is left as written and reported as a to-do.
    /// </summary>
    static async Task<int> MigrateCalculationLists(string projectFolder)
    {
        UpgradeConsole.BeginStep("Calculations");
        try
        {
            var result = await CalculationListMigration.Migrate(projectFolder);
            return ReportMigrationResult(
                result,
                cleanText: "No calculations keyed by field",
                cleanStatus: UpgradeMessageStatus.Skip
            );
        }
        catch (Exception ex)
        {
            return Fail("Error converting calculations to a list", ex);
        }
    }

    /// <summary>
    /// Points the app's schema references at the app frontend distribution matching the Altinn.App package
    /// version this run set in the project file. A run that set none (a rerun, or project references) warns instead.
    /// </summary>
    static async Task<int> MigrateSchemaRefs(string projectFolder, string? appPackageVersion)
    {
        UpgradeConsole.BeginStep("Schema references");
        if (appPackageVersion is null)
        {
            UpgradeConsole.Warning(
                "Kept schema references: no Altinn.App package version was set in this run. Point any $schema still "
                    + "on altinncdn.no at https://altinn.studio/designer/app-dist/<version>/schemas/json/... manually."
            );
            return ExitSuccess;
        }

        try
        {
            var result = await SchemaRefMigration.Migrate(projectFolder, appPackageVersion);
            if (result.ReferencesUpdated > 0)
            {
                UpgradeConsole.Ok(
                    $"Updated {result.ReferencesUpdated} schema reference(s) to {SchemaRefMigration.AppDistUrl(appPackageVersion)}"
                );
            }
            else if (result.Warnings.Count == 0)
            {
                UpgradeConsole.Skip("No altinncdn.no schema references to update");
            }

            foreach (var warning in result.Warnings)
                UpgradeConsole.Warning(warning);

            return ExitSuccess;
        }
        catch (Exception ex)
        {
            return Fail("Error updating schema references", ex);
        }
    }

    // Process exit codes. A job that completes but leaves work for a human (e.g. a legacy flag kept in
    // place) reports ManualActionRequired so tooling can tell "clean" from "needs manual follow-up".
    private const int ExitSuccess = 0;
    private const int ExitError = 1;
    private const int ExitUnsupportedVersion = 2;
    private const int ExitManualActionRequired = 3;

    /// <summary>
    /// Whether an exit code reports a hard error. Any non-zero that isn't the manual-action signal counts
    /// as one, so an unexpected/future non-zero code can never be swallowed into success.
    /// </summary>
    public static bool IsError(int code) => code != ExitSuccess && code != ExitManualActionRequired;

    /// <summary>
    /// Aggregates two job exit codes by severity: a genuine error must never be masked by a
    /// manual-action or success result, and manual-action outranks success. (Numeric order does not
    /// track severity, so this cannot be a plain <see cref="Math.Max(int,int)"/>.)
    /// </summary>
    private static int CombineExitCodes(int current, int next)
    {
        if (IsError(current) || IsError(next))
            return ExitError;
        if (current == ExitManualActionRequired || next == ExitManualActionRequired)
            return ExitManualActionRequired;
        return ExitSuccess;
    }

    private static int WriteError(string message, int exitCode = ExitError)
    {
        UpgradeConsole.WriteErrorLine(message);
        return exitCode;
    }
}
