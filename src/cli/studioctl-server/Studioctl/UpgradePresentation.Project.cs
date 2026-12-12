using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9;

namespace Altinn.Studio.StudioctlServer.Studioctl;

internal static partial class UpgradePresentation
{
    private static IEnumerable<UpgradeMessage> ProjectMessages(UpgradeFinding finding)
    {
        if (finding is { Code: "project.assemblyUsages", Detail: AssemblyRename rename })
        {
            foreach (var site in finding.Evidence)
                yield return new UpgradeMessage(
                    $"{ProjectPath(site.Path)}:{site.Line} names the assembly {rename.Replacement}",
                    Status(finding)
                );
            yield break;
        }

        yield return new UpgradeMessage(ProjectText(finding), Status(finding));
    }

    private static string ProjectText(UpgradeFinding finding)
    {
        var subject = finding.Subject;
        var constraint = finding.Evidence is [{ PackageTarget: { } targetConstraint }] ? targetConstraint : null;
        return (finding.Code, finding.Detail) switch
        {
            ("project.uneditableVersion", _) =>
                "Review the shared package version. Use explicit v8 versions on the app project references or update the dependencies manually.",
            ("project.packageSearchFailed", PackageSearchDiagnostic failure) when constraint is not null =>
                $"dotnet package search failed for {constraint.PackageId} with exit code {constraint.ExitCode}: {failure.Diagnostic}",
            ("project.packageSearchFailed", _) =>
                "Package search failed. Check access to the configured NuGet sources.",
            ("project.noCompatibleTarget", _) when constraint is not null =>
                $"Could not find a common Altinn.App.Api/Altinn.App.Core version with major version {constraint.MajorVersion} "
                    + $"at least {constraint.MinimumVersion} in the configured NuGet package sources.",
            ("project.noCompatibleTarget", _) =>
                "No compatible Altinn.App.Api and Altinn.App.Core versions were found in the configured NuGet sources.",
            ("project.frameworkReadFailed", FrameworkReadFailure failure) =>
                $"Could not read the app's target framework: {FileError(failure.Error)}. Set one explicit, unconditional TargetFramework to {failure.Target} manually before updating its packages, Dockerfile, and dependent projects.",
            ("project.frameworkDeclaration", FrameworkDeclaration framework) =>
                $"The app's target framework is inherited, conditional, or uses a custom import. Set one explicit, unconditional TargetFramework to {framework.Target} in the project and resolve imported framework settings manually before updating its packages, Dockerfile, and dependent projects.",
            ("project.nonliteralFramework", FrameworkTarget framework) =>
                $"The app targets '{framework.Current}'. Set a single literal TargetFramework to {framework.Target} manually before updating its packages, Dockerfile, and dependent projects.",
            ("project.newerFramework", FrameworkTarget framework) =>
                $"Kept newer target framework {framework.Current}. Check its Altinn.App compatibility manually before updating its packages, Dockerfile, and dependent projects; this upgrade targets {framework.Target}.",
            ("project.mixedReferences", _) =>
                "The app declares both Altinn.App package and project references. Select one dependency source and check its framework compatibility manually before updating the target framework, Dockerfile, and dependent projects.",
            ("project.conditionalReferences", _) =>
                "The app selects Altinn.App source references conditionally. Check the active dependency source and its framework compatibility manually before updating the target framework, Dockerfile, and dependent projects.",
            ("project.ambiguousVersions", _) when constraint is not null =>
                $"The app uses floating or ranged Altinn.App v9 versions. Select compatible exact versions at least {constraint.MinimumVersion} manually before updating its target framework, Dockerfile, and dependent projects.",
            ("project.inheritedVersions", _) when constraint is not null =>
                $"Altinn.App references in Directory.Build.props have incompatible or unknown versions. Set compatible exact v9 versions at least {constraint.MinimumVersion} there manually before updating the app's target framework, Dockerfile, and dependent projects.",
            ("project.inheritedReferences", _) =>
                "Altinn.App package references remain in imported properties. Convert those references manually before targeting the source libraries' framework.",
            ("project.studioRootRequired", _) => "studioRoot is required when convertPackageReferences is enabled",
            ("project.studioRootMissingApp", StudioSourcePath source) =>
                $"studioRoot does not contain src/App: {source.Path}",
            ("project.outsideStudioRoot", _) =>
                "convertPackageReferences is only valid for apps inside the Altinn Studio repo root",
            ("project.sourceProjectMissing", StudioSourcePath missing) =>
                $"Project file not found: {missing.Path}. Cannot convert {subject} safely.",
            ("project.sourceReferences", StudioSourcePath source) =>
                $"Altinn.App package references replaced with project references into {source.Path}",
            ("project.packageFloor", AppPackageTarget target) =>
                $"Altinn.App packages are at least {target.MinimumVersion}, target framework {target.Framework}",
            ("project.frameworkCurrent", FrameworkTarget framework) => $"Already targets {framework.Current}",
            ("project.frameworkMoved", FrameworkTarget framework) =>
                $"Target framework moved from {framework.Current} to {framework.Target}",
            ("project.usingsCurrent", _) => $"Implicit usings already enabled with {subject} as a global using",
            ("project.implicitUsingsEnabled", _) => "ImplicitUsings enabled in the project file",
            ("project.globalUsingAdded", _) => $"{subject} added as a global using",
            ("project.packageRemoved", _) => $"{subject} package reference removed",
            ("project.assemblyUnchanged", AssemblyRename rename) => $"The assembly is not named {rename.Previous}",
            ("project.assemblyRenamed", AssemblyRename rename) =>
                $"Assembly renamed from {rename.Previous} to {rename.Replacement}, as in the template",
            ("project.assemblyLaunchFile", AssemblyRename rename) =>
                $"{ProjectPath(subject)} starts {rename.Replacement}.dll",
            ("project.assemblyLaunchEncoding", AssemblyRename rename) =>
                $"{ProjectPath(subject)} is not UTF-8. Replace {rename.Previous}.dll in it with {rename.Replacement}.dll by hand",
            ("project.assemblySourceEncoding", AssemblyRename rename) =>
                $"{ProjectPath(subject)} is not UTF-8. Replace the assembly name {rename.Previous} in it by hand",
            ("project.noDockerfile", _) => "No Dockerfile found",
            ("project.imageTagUpdated", DockerImageTarget image) => $"Updated to .NET image tag '{image.Tag}'",
            ("project.imageTagCurrent", DockerImageTarget image) => $"Already targets .NET image tag '{image.Tag}'",
            ("project.noDotnetImage", _) =>
                "No .NET base image found in the Dockerfile. Update the .NET version by hand to match the app.",
            ("project.packageRaised", PackageDowngrade package) =>
                $"Raised {package.PackageId} to {package.RequiredVersion} to satisfy the v9 dependency floor.",
            ("project.checkPackage", PackageDowngrade package) =>
                $"NuGet resolved {package.PackageId} {package.CurrentVersion}. Check which reference supplies the version and raise it to at least {package.RequiredVersion}.",
            ("project.addPackage", PackageDowngrade package) =>
                $"{package.PackageId} is resolved below the v9 floor {package.RequiredVersion} but has no explicit "
                    + $"PackageReference to raise. Add <PackageReference Include=\"{package.PackageId}\" "
                    + $"Version=\"{package.RequiredVersion}\" /> manually.",
            ("project.remainingDowngrades", RemainingDowngrades) =>
                "Package downgrades remain after the last repair. Check the project's dependencies.",
            ("project.restoreFailed", RestoreFailure failure) =>
                $"Could not complete dotnet restore (exit code {failure.ExitCode})"
                    + (failure.Diagnostic is null ? "." : $": {failure.Diagnostic}"),
            _ => DependentProjectText(finding),
        };
    }

    private static string DependentProjectText(UpgradeFinding finding)
    {
        var project = ProjectPath(finding.Subject);
        return (finding.Code, finding.Detail) switch
        {
            ("project.sdkUnavailable", ProjectLoadFailure failure) =>
                $"Could not find a .NET SDK to read the projects with ({failure.Diagnostic}). Make sure every project referencing the app project targets the app's framework.",
            ("project.appLoadFailed", ProjectLoadFailure failure) =>
                $"Could not read the app project: {failure.Diagnostic} Make sure every project referencing it targets the app's framework.",
            ("project.appFrameworkUnknown", _) => "The app project does not target a single .NET framework",
            ("project.dependentLoadFailed", ProjectLoadFailure failure) =>
                $"Could not read {project}: {failure.Diagnostic} If it references the app project, make sure it targets {failure.Framework}.",
            ("project.noDependents", _) => "No other projects reference the app project",
            ("project.dependentMultiTarget", DependentFramework framework) =>
                $"{project} targets {framework.Current}. Make sure each one is {framework.Target} or later, as it depends on the app project.",
            ("project.dependentUnsupported", DependentFramework framework) =>
                $"{project} depends on the app project but targets '{framework.Current}'. Make sure it targets {framework.Target} or later.",
            ("project.dependentCurrent", DependentFramework framework) =>
                $"{project} already targets {framework.Current}",
            ("project.dependentComputed", DependentFramework framework) =>
                $"{project} targets {framework.Current}, set outside the app repository or computed from other properties. Make it target {framework.Target}.",
            ("project.dependentMoved", DependentFramework framework) =>
                $"{project} moved from {framework.Current} to {framework.Target}{SharedDefinition(framework.Shared)}",
            ("project.dependentMoveFailed", DependentEditFailure failure) =>
                $"{project} targets {failure.Current} and could not be changed automatically{EditProblem(failure)}. Make it target {failure.Target}, as it depends on the app project.",
            _ => throw new InvalidDataException($"Missing project presentation for {finding.Code}."),
        };
    }

    private static string SharedDefinition(SharedFramework? shared)
    {
        if (shared is null)
            return "";
        var file = ProjectPath(shared.Path);
        return shared.OtherProjects.Count == 0
            ? $" (set in {file})"
            : $" (set in {file}, also used by {string.Join(", ", shared.OtherProjects.Select(ProjectPath))})";
    }

    private static string EditProblem(DependentEditFailure failure)
    {
        if (failure.WriteFailure is { } error)
            return $" (could not write {Path.GetFileName(failure.Definition)}: {error.Diagnostic})";
        return failure.LeftChanged ? $", but {ProjectPath(failure.Definition)} was changed anyway, so check it" : "";
    }

    private static string ProjectPath(string relativePath) => relativePath.Replace('/', Path.DirectorySeparatorChar);
}
