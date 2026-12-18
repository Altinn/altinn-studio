using System.ComponentModel;
using Altinn.Studio.Cli.Upgrade.Forms;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;
using NuGet.Versioning;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9;

/// <summary>How the v8-to-v9 upgrade updates the app's library references.</summary>
internal abstract record V9ProjectMode
{
    private V9ProjectMode() { }

    /// <summary>Update package references to the target v9 version, or keep existing project references.</summary>
    public sealed record Packages : V9ProjectMode;

    /// <summary>Replace convertible package references with project references into a local Studio checkout.</summary>
    public sealed record UseStudioProjects(string? Root) : V9ProjectMode;
}

/// <summary>The upgrade of a forms app from v8 to v9 of the app library.</summary>
internal sealed class V8ToV9Upgrade(
    Func<string, NuGetVersion, CancellationToken, Task<DotnetSdk>>? probeSdk = null,
    V9ProjectMode? projectMode = null,
    Func<AppFolder, AppPath, CancellationToken, Task<BuildResult>>? build = null
) : IUpgrade
{
    /// <summary>The most build errors the report lists.</summary>
    internal const int MaxBuildErrors = 25;

    /// <summary>The lowest .NET SDK version that can build a v9 app.</summary>
    internal static readonly NuGetVersion MinimumSdk = NuGetVersion.Parse("11.0.100");

    private const int SourceMajorVersion = 8;

    private StudioProjects? _studioProjects;
    private ProjectReferenceItems? _parentBuildProps;

    internal static FormsAppBaseImages Dockerfile() => new();

    public async Task<Finding?> Preflight(string appFolder, CancellationToken token)
    {
        var probe = probeSdk ?? Dotnet.ProbeSdk;
        foreach (var folder in Dotnet.ExistingFolders(appFolder, AppPath.Parse(AppPaths.App)))
        {
            if (SdkProblem(folder, await probe(folder, MinimumSdk, token)) is { } problem)
                return problem;
        }

        if (projectMode is V9ProjectMode.UseStudioProjects studio)
        {
            _studioProjects = StudioProjects.Inspect(studio.Root, appFolder);
            _parentBuildProps = StudioProjects.FindParentBuildProps(appFolder, studio.Root);
        }
        else
        {
            _studioProjects = null;
            _parentBuildProps = StudioProjects.FindParentBuildProps(appFolder);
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

    public Finding? Unsupported(AppDescription source)
    {
        if (
            source.AppProject is not ProjectDescription.WellFormed project
            || !project.Path.Equals(AppPaths.Project, StringComparison.OrdinalIgnoreCase)
        )
            return null;

        var buildProps = project.BuildPropsReferences ?? _parentBuildProps;
        if (HasAppLibraryProjectReferences(project, buildProps))
            return null;

        var appPackages = project
            .Declarations.Packages.Where(item => FormsAppLibrary.FindName(item.Name) is not null)
            .ToList();
        var editable = appPackages.Select(EditableAppPackage).OfType<FormsAppLibrary>().ToList();
        if (
            TargetsMajor(editable, appPackages.Count, SourceMajorVersion)
            || TargetsMajor(editable, appPackages.Count, V9Packages.First.Major)
        )
            return null;

        if (IsUneditableV8Source(source, project, appPackages, editable.Count))
            return Finding.Manual(
                "project.uneditableVersion",
                $"Review the Altinn.App package references in {project.Path}. Use explicit unconditional versions on the app project references or update the dependencies manually.",
                [new Evidence(project.Path)]
            );

        return Finding.Failed(
            "project.unsupportedSource",
            $"Version(s) in {project.Path} are not supported for the v{SourceMajorVersion} to v{V9Packages.First.Major} upgrade. "
                + $"This upgrade starts with apps on version {SourceMajorVersion}.x and can resume apps already moved to {V9Packages.First.Major}.x. "
                + "Ensure Altinn.App.Api and any explicit Altinn.App.Core reference use the same supported major version.",
            [new Evidence(project.Path)]
        );
    }

    private static FormsAppLibrary? EditableAppPackage(ProjectReferenceItems.Item item) =>
        item
            is {
                Operation: ProjectReferenceItems.Operation.Include,
                Conditional: false,
                VersionAttribute: true,
                VersionOverride: null,
            }
        && FormsAppLibrary.TryParse(new PackageReference(item.Name, item.Version), out var library)
            ? library
            : null;

    private static bool TargetsMajor(List<FormsAppLibrary> editable, int declaredCount, int major) =>
        editable.Count == declaredCount
        && editable.Any(package => FormsAppLibrary.FindBaseName(package.Name) == FormsAppLibrary.ApiPackageName)
        && editable.All(package => package.TargetsMajor(major));

    private static bool IsUneditableV8Source(
        AppDescription source,
        ProjectDescription.WellFormed project,
        List<ProjectReferenceItems.Item> appPackages,
        int editableCount
    )
    {
        if (
            source
                is not AppDescription.FormsApp.LibraryV8OrEarlier
                {
                    Library: { Name: var name, Major: SourceMajorVersion, SemanticVersion: not null },
                }
            || FormsAppLibrary.FindBaseName(name) != FormsAppLibrary.ApiPackageName
            || editableCount == appPackages.Count
            || !appPackages.Any(item => FormsAppLibrary.FindBaseName(item.Name) == FormsAppLibrary.ApiPackageName)
        )
            return false;

        foreach (var reference in project.PackageReferences)
        {
            if (FormsAppLibrary.FindName(reference.Name) is null)
                continue;
            if (!FormsAppLibrary.TryParse(reference, out var library) || !library.TargetsMajor(SourceMajorVersion))
                return false;
        }

        return true;
    }

    public IReadOnlyList<IMigration> Migrations()
    {
        var useStudioProjects = projectMode is V9ProjectMode.UseStudioProjects;
        var framework = new ProjectFramework(
            useStudioProjects ? _studioProjects ?? new StudioProjects.RootRequired() : null,
            _parentBuildProps
        );
        IMigration[] after =
        [
            new DependentProjects(),
            // After DependentProjects so a blocked assembly rename does not keep it
            // from reporting what it finds when project.framework needs manual work.
            new AssemblyName(),
            .. V9Packages.Removals.Select(removal => new RemovedPackage(removal)),
            new ImplicitUsings(),
            new JwtValidationCert(),
            // After RemovedPackage so removed packages are not checked. Studio projects use local references.
            .. (useStudioProjects ? Array.Empty<IMigration>() : [new PackagesForV9(), new PackageFloors()]),
            new UnusedPdfFormatters(),
            new KnownScenarios(),
            new UnlockForLaterTask(),
            new DeleteAppOwnedDataAtProcessEnd(),
            new ProcessHooks(),
            new MovedNamespaces(
                "csharp.openApiNamespace",
                "OpenAPI namespace",
                V8Code.Program,
                ("Microsoft.OpenApi.Models", "Microsoft.OpenApi")
            ),
            // Before the migrations that move names to v9, while the code still compiles against v8: it changes only
            // what it can check there.
            new ServiceInterfaces(),
            // Also while the code compiles against v8, where the method that reads a secret is GetSecretAsync.
            new SecretsClientCalls(),
            // Before the using directives of IServiceTask move, while the code still compiles against v8.
            new ServiceTaskExecute(),
            new MovedNamespaces(
                "csharp.serviceTaskNamespace",
                "IServiceTask namespace",
                V8Code.Files,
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
                V8Code.Files,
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
                V8Code.Files,
                ("Altinn.App.Core.Features.FileAnalyzis", "Altinn.App.Core.Features.FileAnalysis")
            ),
            new RemovedTextService(),
            new AppMetadataProperties(),
            new AppResourcesParameterNames(),
            // Before RemovedApis, which then reports only the Application Insights code that is left.
            new UnusedApplicationInsightsUsings(),
            new AuthenticationPackageDependencyUsings(),
            new AppConfigurationCalls(),
            new SubscriptionKeyHeaders(),
            // After the migrations that remove code, so that a using directive they leave unused goes.
            new AuthenticationPackageUsings(),
            new RedundantUsings(),
            // Reports what the C# migrations leave, so it waits for them as they wait for the framework.
            new Requiring(new RemovedApis(), ProjectFramework.MigrationId, onlyToEdit: false),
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
            new TelemetrySettings(),
            new PlatformCredentialSettings(),
            // After the settings migrations above, so that a section is removed when their removals and its own leave it
            // empty.
            new RuntimeSettings(),
            new AppFileNameCase(),
            new LaunchSettings(),
            new TextResourceKeys(),
            // After the renaming of text keys, so that a description moves to the key its text has now.
            new ValidationTextKeys(),
            new RequiredIndicatorTexts(),
            new NullLayoutProperties(),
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
            // These work on the folders the move left: the task folders, or the app's own where it moved nothing. They
            // wait while the move is blocked or failed.
            new InTaskFolders(new SubformPdfConfig()),
            new InTaskFolders(new InvalidValidationMasks()),
            new InTaskFolders(new ServiceTaskPages()),
            new IndexCshtml(),
            // After TaskFolders so findings name the final task folder paths and read migrated App/ui/Settings.json.
            new NavigationValidation(),
            // After TaskFolders for the same reason.
            new RemovedComponents(),
            new DataTypeTaskIds(),
            new InTaskFolders(new PdfServiceTasks()),
            new ServiceOwnerPolicy(),
            // Puts its task after the PDF task inserted for the same task.
            new InTaskFolders(new EFormidlingServiceTasks()),
            // After the migrations that put PDF and eFormidling service tasks into the process.
            new InsertedServiceTaskPolicy(),
            // After the migrations that insert service tasks, so that it names a gateway after one of them.
            new GatewaysAfterServiceTasks(),
            new FiksArkivFeedbackTasks(),
            new FeedbackTasksBehindServiceTasks(),
            new ConfirmationAtProcessEnd(),
            new CustomTaskTypes(),
            // After ConditionalRendering and TaskFolders so converted hidden expressions are seen and final paths are named.
            new RemoveHiddenDataSetting(),
            new FiksArkivSettings(),
            new AllowedContributors(),
            // After the data types have their v9 taskIds and allowedContributors, and the process its service tasks.
            new SigningSetup(),
            new GeneratedFileContentTypes(),
            new DeploymentSpec(),
            // Last app migration: rewrites $schema across every JSON file under App/, including files created or moved earlier.
            new SchemaRefs(usePackageVersion: !useStudioProjects),
            // Last, so that the description of the app it reads, and the Dockerfile it compares, are as the upgrade
            // leaves them. Reading the description orders it after every migration that edits a file the description
            // is read from, such as the assembly rename.
            Dockerfile(),
        ];
        // An app must never end up with v9 code or configuration on v8 packages. Checks can still report.
        return [framework, .. after.Select(migration => new Requiring(migration, framework.Id, onlyToEdit: true))];
    }

    // A migration that works on the folders the move to task folders left.
    private sealed class InTaskFolders(IMigration inner) : IMigration
    {
        public string Id => inner.Id;
        public string Name => inner.Name;
        public string CleanMessage => inner.CleanMessage;

        public void Define(MigrationBuilder migration)
        {
            inner.Define(migration);
            migration.Follows(TaskFolders.MigrationId);
        }
    }

    // A migration that requires another, or, with onlyToEdit, one that requires it when it edits and can check without it.
    private sealed class Requiring(IMigration inner, string requiredId, bool onlyToEdit) : IMigration
    {
        public string Id => inner.Id;
        public string Name => inner.Name;
        public string CleanMessage => inner.CleanMessage;

        public void Define(MigrationBuilder migration)
        {
            inner.Define(migration);
            if (migration.HasEdits || !onlyToEdit)
                migration.Requires(requiredId);
        }
    }

    public async Task<Verification> Verify(AppDescription before, AppSnapshot after, VerificationRun run)
    {
        run.Token.ThrowIfCancellationRequested();
        if (VerifyProject(before, after.Description) is { } problem)
            return new Verification(problem);

        var project = AppPath.Parse(AppPaths.Project);
        if (after.Find(project) is null)
            return new Verification(null);

        // The build needs the restored packages in its own folder, so an earlier restore does not do for it.
        var builds = BuildsInToolFolder(after.Description);
        var (restore, lockFiles) =
            !builds
            && run.TryGet(V9Packages.Value) is { Restored: { } cached } planned
            && planned.MatchesRestored(after, project)
                ? (cached.Result, cached.LockFiles)
                : await run.Tools.Use(
                    after,
                    folder => V9Packages.RestorePlanned(folder, project, run.Token),
                    run.Token
                );

        if (restore.Error is { } error)
            return new Verification(
                Finding.Manual(
                    "project.restoreFailed",
                    $"Could not restore the upgraded {project}. Resolve the package errors and run dotnet restore again. {error}",
                    [new Evidence(project)]
                )
            );

        if (run.Get(V8Code.Analysis)?.Packages is { } original && restore.Packages is { } result)
        {
            foreach (var warning in V9Packages.LostDependencies(original, result, project, run.Token))
                run.Report(warning);
        }

        if (builds)
            await run.Tools.Use(
                after,
                async folder =>
                {
                    await CheckBuild(folder, project, run);
                    return true;
                },
                run.Token
            );
        return new Verification(null, lockFiles);
    }

    // A project the upgrade could not move to v9 would build as v8, and references to the projects of a Studio checkout
    // do not resolve from the private folder.
    private bool BuildsInToolFolder(AppDescription app) =>
        projectMode is not V9ProjectMode.UseStudioProjects
        && app.AppProject is ProjectDescription.WellFormed project
        && !HasAppLibraryProjectReferences(project, project.BuildPropsReferences ?? _parentBuildProps)
        && EditableAppLibraryPackages(project) is { Count: > 0 } packages
        && packages.TrueForAll(package => package.Version.Major == V9Packages.First.Major);

    /// <summary>
    /// Builds the upgraded app, so the report says when it does not build. The migrations report what they could not do,
    /// but only the compiler and the analyzers of the app library know whether what is left builds.
    /// </summary>
    internal async Task CheckBuild(AppFolder folder, AppPath project, ToolRun run)
    {
        BuildResult result;
        try
        {
            result = await (build ?? Dotnet.Build)(folder, project, run.Token);
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or Win32Exception)
        {
            run.Report(
                Finding.Manual(
                    "project.buildNotRun",
                    $"Could not build the upgraded app: {error.Message}. Run dotnet build to check it.",
                    [new Evidence(project)]
                )
            );
            return;
        }

        if (result.ExitCode == 0)
            return;

        run.Report(
            Finding.Manual(
                "project.buildFailed",
                result.Errors.Count == 0
                    ? $"The upgraded app does not build yet: dotnet build exited with {result.ExitCode}. Run dotnet build to see why."
                    : $"The upgraded app does not build yet: dotnet build reports {result.Errors.Count} error(s). Fix them, then run dotnet build again.",
                [new Evidence(project)]
            )
        );
        foreach (var error in result.Errors.Take(MaxBuildErrors))
            run.Report(
                Finding.Manual(
                    "project.buildError",
                    error.Text,
                    [error.Path is { } path ? new Evidence(path, error.Line) : new Evidence(project)]
                )
            );
        if (result.Errors.Count > MaxBuildErrors)
            run.Report(
                Finding.Manual(
                    "project.buildError",
                    $"... and {result.Errors.Count - MaxBuildErrors} more. Run dotnet build to see them all.",
                    [new Evidence(project)]
                )
            );
    }

    internal Finding? VerifyProject(AppDescription before, AppDescription after)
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

        if (
            projectMode is V9ProjectMode.UseStudioProjects
            || HasAppLibraryProjectReferences(beforeProject, beforeProject.BuildPropsReferences ?? _parentBuildProps)
        )
            return null;

        var beforePackages = EditableAppLibraryPackages(beforeProject);
        if (beforePackages is null || beforePackages.Count == 0)
            return null;

        var afterPackages = EditableAppLibraryPackages(afterProject);
        var afterHasProjects = HasAppLibraryProjectReferences(afterProject, afterProject.BuildPropsReferences);
        if (
            afterHasProjects
            || afterPackages is null
            || !(beforePackages.SequenceEqual(afterPackages) || PreservesPackageTarget(beforePackages, afterPackages))
        )
            return Finding.Failed(
                "project.packageTargetMismatch",
                $"The planned {beforeProject.Path} does not preserve the app package references at version {V9Packages.First} or later within v{V9Packages.First.Major}. Check Altinn.App.Api and Altinn.App.Core. No changes were applied.",
                [new Evidence(beforeProject.Path)]
            );

        return null;
    }

    private static List<(string Name, NuGetVersion Version, bool IsPullRequestBuild)>? EditableAppLibraryPackages(
        ProjectDescription.WellFormed project
    )
    {
        var items = project
            .Declarations.Packages.Where(item => FormsAppLibrary.FindName(item.Name) is not null)
            .ToList();
        if (items.Count == 0)
            return [];

        var editable = new List<(string Name, NuGetVersion Version, bool IsPullRequestBuild)>(items.Count);
        foreach (var item in items)
        {
            if (!PackageVersions.TryReadEditable(item, out var version, out _))
                return null;

            editable.Add(
                (V9Packages.ReleasedName(item.Name) ?? item.Name, version, V9Packages.IsPullRequestBuild(item.Name))
            );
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

    private static bool PreservesPackageTarget(
        List<(string Name, NuGetVersion Version, bool IsPullRequestBuild)> before,
        List<(string Name, NuGetVersion Version, bool IsPullRequestBuild)> after
    ) =>
        before.Count == after.Count
        && before
            .Zip(after)
            .All(pair =>
                pair.First.Name == pair.Second.Name
                && !pair.Second.IsPullRequestBuild
                && pair.Second.Version.Major == V9Packages.First.Major
                && pair.Second.Version >= V9Packages.First
                && (pair.First.IsPullRequestBuild || pair.Second.Version >= pair.First.Version)
            );

    private static bool HasAppLibraryProjectReferences(
        ProjectDescription.WellFormed project,
        ProjectReferenceItems? buildProps
    ) => project.Declarations.Projects.Concat(buildProps?.Projects ?? []).Any(ProjectFramework.IsAppLibraryProject);
}
