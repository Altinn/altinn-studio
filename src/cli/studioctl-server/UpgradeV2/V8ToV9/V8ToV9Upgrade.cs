using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;
using NuGet.Versioning;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>The upgrade of a forms app from v8 to v9 of the app library.</summary>
internal sealed class V8ToV9Upgrade(Func<string, NuGetVersion, CancellationToken, Task<DotnetSdk>>? probeSdk = null)
    : IUpgrade
{
    /// <summary>The lowest .NET SDK version that can build a v9 app.</summary>
    internal static readonly NuGetVersion MinimumSdk = NuGetVersion.Parse("11.0.100");

    public async Task<Finding?> Preflight(string appFolder, CancellationToken token)
    {
        var probe = probeSdk ?? Dotnet.ProbeSdk;
        foreach (var folder in Dotnet.ExistingFolders(appFolder, AppPath.Parse(AppPaths.App)))
        {
            if (SdkProblem(folder, await probe(folder, MinimumSdk, token)) is { } problem)
                return problem;
        }
        return null;
    }

    internal static Finding? SdkProblem(string folder, DotnetSdk sdk)
    {
        var required = $"Upgrading to v9 requires .NET SDK {MinimumSdk} or newer.";
        var download = $"https://dotnet.microsoft.com/download/dotnet/{MinimumSdk.Major}.0";

        return sdk switch
        {
            DotnetSdk.Compatible { Version: var version } when version >= MinimumSdk => null,
            DotnetSdk.Compatible { Version: var selected } => NotInstalled(folder, selected, null, required, download),
            DotnetSdk.StartFailed { Selected: null, Error: var error } => Finding.Failed(
                "sdk.start",
                $"dotnet could not be started for {folder}: {error}. {required} SDK download: {download}."
            ),
            DotnetSdk.StartFailed { Selected: { } selected, Error: var error } => Finding.Failed(
                "sdk.listStart",
                $".NET SDK {selected} is selected for {folder}. {required} dotnet --list-sdks could not be started: {error}."
            ),
            DotnetSdk.CommandFailed
            {
                Selected: null,
                ExitCode: var code,
                StandardOutput: var stdout,
                StandardError: var stderr,
            } => Finding.Failed(
                "sdk.versionFailed",
                WithOutput($"dotnet --version failed for {folder} (exit code {code}). {required}", stdout, stderr)
            ),
            DotnetSdk.CommandFailed
            {
                Selected: { } selected,
                ExitCode: var code,
                StandardOutput: var stdout,
                StandardError: var stderr,
            } => Finding.Failed(
                "sdk.listFailed",
                WithOutput(
                    $".NET SDK {selected} is selected for {folder}. {required} dotnet --list-sdks failed (exit code {code}).",
                    stdout,
                    stderr
                )
            ),
            DotnetSdk.InvalidVersion { StandardOutput: var stdout, StandardError: var stderr } => Finding.Failed(
                "sdk.invalidVersion",
                WithOutput(
                    $"Could not read the .NET SDK version dotnet selects for {folder}. {required}",
                    stdout,
                    stderr
                )
            ),
            DotnetSdk.Older { Selected: var selected, Installed: var installed, GlobalJson: var globalJson } =>
                OlderSdkProblem(folder, selected, installed, globalJson, required, download),
            _ => throw new InvalidOperationException($"Unexpected SDK probe result: {sdk}"),
        };
    }

    private static Finding OlderSdkProblem(
        string folder,
        NuGetVersion selected,
        ValueList<NuGetVersion> installed,
        string? globalJson,
        string required,
        string download
    )
    {
        var eligible = installed.Where(version => version >= MinimumSdk).Max();
        if (eligible is null)
            return NotInstalled(folder, selected, globalJson, required, download);

        var selectedText = $".NET SDK {selected} is selected for {folder}. {required}";
        var availableText = $".NET SDK {eligible} is available to dotnet in {folder}.";
        var prereleaseSuffix = eligible.IsPrerelease ? " and allowPrerelease to true." : ".";
        var hint = globalJson is null
            ? "dotnet does not select it."
            : $"Set sdk.version in {globalJson} to {eligible}{prereleaseSuffix}";
        return Finding.Failed("sdk.notSelected", $"{selectedText} {availableText} {hint}");
    }

    private static Finding NotInstalled(
        string folder,
        NuGetVersion selected,
        string? globalJson,
        string required,
        string download
    )
    {
        var suffix = globalJson is null ? "" : $" SDK selection is configured by {globalJson}.";
        return Finding.Failed(
            "sdk.notInstalled",
            $".NET SDK {selected} is selected for {folder}. {required} No .NET SDK {MinimumSdk} or newer is available to dotnet in {folder}. SDK download: {download}.{suffix}"
        );
    }

    private static string WithOutput(string message, string stdout, string stderr)
    {
        List<string> blocks = [message];
        if (!string.IsNullOrWhiteSpace(stderr))
            blocks.Add($"dotnet stderr:\n{stderr.Trim()}");
        if (!string.IsNullOrWhiteSpace(stdout))
            blocks.Add($"dotnet stdout:\n{stdout.Trim()}");
        return string.Join("\n\n", blocks);
    }

    public Finding? Unsupported(AppDescription source) => null;

    public IReadOnlyList<IMigration> Migrations(AppDescription source)
    {
        var framework = new ProjectFramework();
        return
        [
            new AssemblyName(),
            framework,
            .. AfterFramework(
                framework.Id,
                [
                    new DockerfileImages(),
                    new DependentProjects(),
                    new RemovedPackage(
                        "project.swashbuckle",
                        "Swashbuckle package",
                        "Swashbuckle.AspNetCore",
                        "Altinn.App.Api brings it in v9, at the version it needs."
                    ),
                    new RemovedPackage(
                        "project.loggingDebug",
                        "Logging.Debug package",
                        "Microsoft.Extensions.Logging.Debug",
                        "The framework v9 runs on has the debug logger, and the package's own does not build beside it."
                    ),
                    new ImplicitUsings(),
                    // After RemovedPackage so removed packages are not checked.
                    new PackagesForV9(),
                    new PackageFloors(),
                    new UnusedPdfFormatters(),
                    new KnownScenarios(),
                    new MovedNamespaces(
                        "csharp.openApiNamespace",
                        "OpenAPI namespace",
                        FormsAppFiles.Program,
                        ("Microsoft.OpenApi.Models", "Microsoft.OpenApi")
                    ),
                    new MovedNamespaces(
                        "csharp.serviceTaskNamespace",
                        "IServiceTask namespace",
                        FormsAppFiles.Code,
                        (
                            "Altinn.App.Core.Internal.Process.ProcessTasks.ServiceTasks",
                            "Altinn.App.Core.Features.Process"
                        )
                    ),
                    // Before the eFormidling namespaces move. Receiver is then in a namespace v8 does not have, and the
                    // compiler no longer finds the methods that implement the receivers.
                    new EFormidlingHookSignatures(),
                    // The client for eFormidling is part of Altinn.App.Core in v9. Altinn.EFormidlingClient.Extensions has no
                    // namespace to move to.
                    new MovedNamespaces(
                        "csharp.eFormidlingClientNamespaces",
                        "eFormidling client namespaces",
                        FormsAppFiles.Code,
                        ("Altinn.Common.EFormidlingClient", "Altinn.App.Core.EFormidling.Interface"),
                        ("Altinn.Common.EFormidlingClient.Configuration", "Altinn.App.Core.EFormidling.Configuration"),
                        ("Altinn.Common.EFormidlingClient.Models", "Altinn.App.Core.EFormidling.Models"),
                        ("Altinn.Common.EFormidlingClient.Models.SBD", "Altinn.App.Core.EFormidling.Models.SBD")
                    ),
                    new EFormidlingRegistration(),
                    new CancellationTokenParameters(),
                    new CorrespondenceApis(),
                    new PlatformHttpExceptionApis(),
                    new NotificationClients(),
                    new ExclusiveGatewaySignature(),
                    new ProcessTaskLifecycle(),
                    new AsyncSuffixApis(),
                    // After the Async suffix migration, which rewrites the calls of RemoveHiddenData that v8 made
                    // synchronously. This one leaves those calls to it.
                    new RemovedArguments(),
                    new MisspelledApis(),
                    new MovedNamespaces(
                        "csharp.fileAnalysisNamespace",
                        "FileAnalysis namespace",
                        FormsAppFiles.Code,
                        ("Altinn.App.Core.Features.FileAnalyzis", "Altinn.App.Core.Features.FileAnalysis")
                    ),
                    new RemovedTextService(),
                    new AppMetadataProperties(),
                    new AppResourcesParameterNames(),
                    new RedundantUsings(),
                    new RemovedApis(),
                    new Application(),
                    new DataTypes(),
                    new TextResources(),
                    new ProcessTasks(),
                    new LayoutComponents(),
                    new RuleConfigurations(),
                    new PolicyRules(),
                    new Calculations(),
                    // Before every migration that reads the tasks of the process, so that they read them as v9 does.
                    new LegacyTaskTypes(),
                    new ServiceTaskElements(),
                    new MaskinportenSettingsSection(),
                    new ObsoletePathSettings(),
                    new ObsoleteSettings(),
                    new AppFileNameCase(),
                    new LaunchSettings(),
                    new TextResourceKeys(),
                    // After the renaming of text keys, so that a description moves to the key its text has now.
                    new ValidationTextKeys(),
                    new RequiredIndicatorTexts(),
                    new OrganizationLookups(),
                    new BindingNames(),
                    new Datepickers(),
                    new Headings(),
                    new FileUploadsWithTags(),
                    new ComponentFormProperties(),
                    new OptionSources(),
                    new UnreadLayoutProperties(),
                    new GridXl(),
                    new SaveWhileTyping(),
                    new BackButtons(),
                    new InvalidValidations(),
                    new DeprecatedLayoutProperties(),
                    new ConditionalRendering(),
                    new OptionalIndicators(),
                    new CalculationLists(),
                    // Before the rule files are deleted.
                    new DataProcessing(),
                    new RuleFiles(),
                    new TaskFolders(),
                    new SubformPdfConfig(),
                    new InvalidValidationMasks(),
                    new ServiceTaskPages(),
                    new IndexCshtml(),
                    // After TaskFolders so findings name the final task folder paths and read migrated App/ui/Settings.json.
                    new NavigationValidation(),
                    new DataTypeTaskIds(),
                    new PdfServiceTasks(),
                    new ServiceOwnerPolicy(),
                    new EFormidlingServiceTasks(),
                    // After the migrations that put PDF and eFormidling service tasks into the process.
                    new InsertedServiceTaskPolicy(),
                    new FeedbackTasksBehindServiceTasks(),
                    new ConfirmationAtProcessEnd(),
                    new CustomTaskTypes(),
                    // After ConditionalRendering and TaskFolders so converted hidden expressions are seen and final paths are named.
                    new RemoveHiddenDataSetting(),
                    new FiksArkivSettings(),
                    new AllowedContributors(),
                    new GeneratedFileContentTypes(),
                    // Last app migration: rewrites $schema across every JSON file under App/, including files created or moved earlier.
                    new SchemaRefs(),
                ]
            ),
            new RemovedPackage(
                "project.loggingDebug",
                "Logging.Debug package",
                "Microsoft.Extensions.Logging.Debug",
                "The framework v9 runs on has the debug logger, and the package's own does not build beside it."
            ),
            new ImplicitUsings(),
            // After RemovedPackage so removed packages are not checked.
            new PackagesForV9(),
            new PackageFloors(),
            new UnusedPdfFormatters(),
            new KnownScenarios(),
            new MovedNamespaces(
                "csharp.openApiNamespace",
                "OpenAPI namespace",
                FormsAppFiles.Program,
                ("Microsoft.OpenApi.Models", "Microsoft.OpenApi")
            ),
            new MovedNamespaces(
                "csharp.serviceTaskNamespace",
                "IServiceTask namespace",
                FormsAppFiles.Code,
                ("Altinn.App.Core.Internal.Process.ProcessTasks.ServiceTasks", "Altinn.App.Core.Features.Process")
            ),
            // Before the eFormidling namespaces move. Receiver is then in a namespace v8 does not have, and the
            // compiler no longer finds the methods that implement the receivers.
            new EFormidlingHookSignatures(),
            // The client for eFormidling is part of Altinn.App.Core in v9. Altinn.EFormidlingClient.Extensions has no
            // namespace to move to.
            new MovedNamespaces(
                "csharp.eFormidlingClientNamespaces",
                "eFormidling client namespaces",
                FormsAppFiles.Code,
                ("Altinn.Common.EFormidlingClient", "Altinn.App.Core.EFormidling.Interface"),
                ("Altinn.Common.EFormidlingClient.Configuration", "Altinn.App.Core.EFormidling.Configuration"),
                ("Altinn.Common.EFormidlingClient.Models", "Altinn.App.Core.EFormidling.Models"),
                ("Altinn.Common.EFormidlingClient.Models.SBD", "Altinn.App.Core.EFormidling.Models.SBD")
            ),
            new EFormidlingRegistration(),
            new CancellationTokenParameters(),
            new CorrespondenceApis(),
            new PlatformHttpExceptionApis(),
            new NotificationClients(),
            new ExclusiveGatewaySignature(),
            // Before ProcessTaskLifecycle so rewritten Define methods and updated port stubs count as the task's own.
            new PreviewPipelines(),
            new ProcessTaskLifecycle(),
            new AsyncSuffixApis(),
            // After the Async suffix migration, which rewrites the calls of RemoveHiddenData that v8 made
            // synchronously. This one leaves those calls to it.
            new RemovedArguments(),
            new MisspelledApis(),
            new MovedNamespaces(
                "csharp.fileAnalysisNamespace",
                "FileAnalysis namespace",
                FormsAppFiles.Code,
                ("Altinn.App.Core.Features.FileAnalyzis", "Altinn.App.Core.Features.FileAnalysis")
            ),
            new RemovedTextService(),
            new AppMetadataProperties(),
            new AppResourcesParameterNames(),
            new RedundantUsings(),
            new RemovedApis(),
            new Application(),
            new DataTypes(),
            new TextResources(),
            new ProcessTasks(),
            new LayoutComponents(),
            new RuleConfigurations(),
            new PolicyRules(),
            new Calculations(),
            // Before every migration that reads the tasks of the process, so that they read them as v9 does.
            new LegacyTaskTypes(),
            new ServiceTaskElements(),
            new MaskinportenSettingsSection(),
            new ObsoletePathSettings(),
            new ObsoleteSettings(),
            new AppFileNameCase(),
            new LaunchSettings(),
            new TextResourceKeys(),
            // After the renaming of text keys, so that a description moves to the key its text has now.
            new ValidationTextKeys(),
            new RequiredIndicatorTexts(),
            new OrganizationLookups(),
            new BindingNames(),
            new Datepickers(),
            new Headings(),
            new FileUploadsWithTags(),
            new ComponentFormProperties(),
            new OptionSources(),
            new UnreadLayoutProperties(),
            new GridXl(),
            new SaveWhileTyping(),
            new BackButtons(),
            new InvalidValidations(),
            new DeprecatedLayoutProperties(),
            new ConditionalRendering(),
            new OptionalIndicators(),
            new CalculationLists(),
            // Before the rule files are deleted.
            new DataProcessing(),
            new RuleFiles(),
            new TaskFolders(),
            new SubformPdfConfig(),
            new InvalidValidationMasks(),
            new ServiceTaskPages(),
            new IndexCshtml(),
            // After TaskFolders so findings name the final task folder paths and read migrated App/ui/Settings.json.
            new NavigationValidation(),
            new DataTypeTaskIds(),
            new PdfServiceTasks(),
            new ServiceOwnerPolicy(),
            new EFormidlingServiceTasks(),
            // After the migrations that put PDF and eFormidling service tasks into the process.
            new InsertedServiceTaskPolicy(),
            new FeedbackTasksBehindServiceTasks(),
            new ConfirmationAtProcessEnd(),
            new CustomTaskTypes(),
            // After ConditionalRendering and TaskFolders so converted hidden expressions are seen and final paths are named.
            new RemoveHiddenDataSetting(),
            new FiksArkivSettings(),
            new AllowedContributors(),
            new GeneratedFileContentTypes(),
            // Last app migration: rewrites $schema across every JSON file under App/, including files created or moved earlier.
            new SchemaRefs(),
        ];
    }

    // Everything after the framework step that edits files requires it to have completed, so an app never ends up with
    // v9 code or configuration on v8 packages. Migrations that declare no edits only report and are left unwrapped.
    private static IEnumerable<IMigration> AfterFramework(string frameworkId, IReadOnlyList<IMigration> migrations) =>
        migrations.Select(migration =>
            MigrationBuilder.Define(migration).Edits.Count > 0 ? new Requiring(migration, frameworkId) : migration
        );

    private sealed class Requiring(IMigration inner, string requiredId) : IMigration
    {
        public string Id => inner.Id;
        public string Name => inner.Name;
        public string CleanMessage => inner.CleanMessage;

        public void Define(MigrationBuilder migration)
        {
            inner.Define(migration);
            migration.Requires(requiredId);
        }
    }

    public Finding? Verify(AppDescription before, AppDescription after)
    {
        if (before.AppProject is not ProjectDescription.WellFormed beforeProject)
            return null;

        if (
            after.AppProject is not ProjectDescription.WellFormed afterProject
            || afterProject.Path != beforeProject.Path
        )
            return Finding.Failed(
                "project.unreadable",
                $"The planned {beforeProject.Path} is missing or unreadable after the upgrade. No changes were applied.",
                [new Evidence(beforeProject.Path)]
            );

        if (HasAppLibraryProjectReferences(beforeProject))
            return null;

        var beforePackages = EditableAppLibraryPackages(beforeProject);
        if (beforePackages is null || beforePackages.Count == 0)
            return null;

        var afterPackages = EditableAppLibraryPackages(afterProject);
        var afterHasProjects = HasAppLibraryProjectReferences(afterProject);
        var beforeAlreadyV9 = beforePackages.All(package =>
            package.Version.Major == V9Packages.First.Major && package.Version >= V9Packages.First
        );
        if (
            !beforeAlreadyV9
            && !afterHasProjects
            && afterPackages is not null
            && SamePackages(beforePackages, afterPackages)
        )
            return null;

        if (afterHasProjects || afterPackages is null || !PreservesPackageTarget(beforePackages, afterPackages))
            return Finding.Failed(
                "project.packageTargetMismatch",
                $"The planned {beforeProject.Path} does not preserve the app package references at version {V9Packages.First} or later within v{V9Packages.First.Major}. Check Altinn.App.Api and Altinn.App.Core. No changes were applied.",
                [new Evidence(beforeProject.Path)]
            );

        return null;
    }

    private static List<(string Name, NuGetVersion Version)>? EditableAppLibraryPackages(
        ProjectDescription.WellFormed project
    )
    {
        var items = project.Declarations.Packages.Where(item => V9Packages.IsAppLibrary(item.Name)).ToList();
        if (items.Count == 0)
            return [];

        var editable = new List<(string Name, NuGetVersion Version)>(items.Count);
        foreach (var item in items)
        {
            if (
                item.Operation != ProjectReferenceItems.Operation.Include
                || item.Conditional
                || item.VersionOverride is not null
                || !PackageVersions.TryParseExact(item.Version, out var version, out _)
            )
                return null;

            editable.Add((FormsAppLibrary.FindName(item.Name) ?? item.Name, version));
        }

        editable.Sort(
            static (left, right) =>
            {
                var name = StringComparer.Ordinal.Compare(left.Name, right.Name);
                return name != 0 ? name : left.Version.CompareTo(right.Version);
            }
        );
        return editable;
    }

    private static bool SamePackages(
        List<(string Name, NuGetVersion Version)> left,
        List<(string Name, NuGetVersion Version)> right
    ) =>
        left.Count == right.Count
        && left.Zip(right)
            .All(pair => pair.First.Name == pair.Second.Name && pair.First.Version == pair.Second.Version);

    private static bool PreservesPackageTarget(
        List<(string Name, NuGetVersion Version)> before,
        List<(string Name, NuGetVersion Version)> after
    ) =>
        before.Count == after.Count
        && before
            .Zip(after)
            .All(pair =>
                pair.First.Name == pair.Second.Name
                && pair.Second.Version.Major == V9Packages.First.Major
                && pair.Second.Version >= V9Packages.First
                && pair.Second.Version >= pair.First.Version
            );

    private static bool HasAppLibraryProjectReferences(ProjectDescription.WellFormed project) =>
        project
            .Declarations.Projects.Concat(project.BuildPropsReferences?.Projects ?? [])
            .Any(item =>
                item.Operation == ProjectReferenceItems.Operation.Include
                && (
                    item.Name.Contains(FormsAppLibrary.ApiPackageName, StringComparison.OrdinalIgnoreCase)
                    || item.Name.Contains(FormsAppLibrary.CorePackageName, StringComparison.OrdinalIgnoreCase)
                )
            );
}
