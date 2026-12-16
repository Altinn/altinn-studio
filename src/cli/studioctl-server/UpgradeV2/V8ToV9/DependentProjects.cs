using System.Text.RegularExpressions;
using Altinn.Studio.Cli.UpgradeV2.Forms;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>
/// Moves projects in the repository that reference the app project (directly or through another project) to the app's
/// target framework. A project cannot reference one built for a newer framework (NU1201).
/// </summary>
/// <remarks>
/// Reads project files as XML without running MSBuild. A dependent project that writes one unconditional literal
/// <c>TargetFramework</c> lower than the app's gets updated; anything else (properties, shared props, conditions,
/// multiple frameworks, or imports) is left to a person.
/// </remarks>
internal sealed partial class DependentProjects : IMigration
{
    /// <summary>
    /// How many folders below the repository root a dependent project may sit, so that <c>Tests/Tests.csproj</c> and
    /// <c>test/App.Tests/App.Tests.csproj</c> are found without walking deeper unrelated trees.
    /// </summary>
    internal const int MaxProjectDepth = 3;

    public string Id => "project.dependentProjects";
    public string Name => "Dependent projects";
    public string CleanMessage => "No dependent projects need a target framework update";

    public void Define(MigrationBuilder migration)
    {
        var projects = migration.Edits(FormsAppFiles.Projects);
        migration.Runs(run =>
        {
            var opened = run.Open(projects);
            var appFile = opened.FirstOrDefault(file =>
                string.Equals(file.Path.Value, AppPaths.Project, StringComparison.OrdinalIgnoreCase)
            );
            if (appFile is null)
                return;

            var appProject = ProjectFile.Read(appFile.Document);
            if (!TryReadAppFramework(appProject, out var appBaseFramework, out var appVersion))
                return;

            var candidates = new List<(OpenFile<ProjectFileDocument> File, ProjectFile Project)>();
            foreach (var file in opened)
            {
                if (ReferenceEquals(file, appFile) || !IsCandidatePath(file.Path))
                    continue;
                candidates.Add((file, ProjectFile.Read(file.Document)));
            }

            if (candidates.Count == 0)
                return;

            var dependents = FindDependents(candidates, appFile.Path);
            foreach (var (file, project) in dependents)
                MigrateDependent(file, project, appBaseFramework, appVersion, run);
        });
    }

    private static void MigrateDependent(
        OpenFile<ProjectFileDocument> file,
        ProjectFile project,
        string appBaseFramework,
        Version appVersion,
        MigrationRun run
    )
    {
        var multiTargets = project.Properties.Where(property => Is(property.Name, "TargetFrameworks")).ToList();
        if (multiTargets.Count > 0)
        {
            var values = string.Join("; ", multiTargets.Select(property => property.Value).Where(v => v.Length > 0));
            run.Report(
                Finding.Manual(
                    "project.dependentMultiTarget",
                    $"{file.Path} sets TargetFrameworks ({values}). Make sure each target framework is {appBaseFramework} or later, as it depends on the app project.",
                    [new Evidence(file.Path, Symbol: "TargetFrameworks")]
                )
            );
            return;
        }

        var frameworks = project.Properties.Where(property => Is(property.Name, "TargetFramework")).ToList();
        if (frameworks.Count == 0)
        {
            var source = project.ImportsFiles
                ? "has no TargetFramework element and imports another MSBuild file"
                : $"has no TargetFramework element (it may be inherited from {AppPaths.BuildPropsName})";
            run.Report(
                Finding.Manual(
                    "project.dependentComputed",
                    $"{file.Path} {source}. Make sure it targets {appBaseFramework} or later, as it depends on the app project.",
                    [new Evidence(file.Path, Symbol: "TargetFramework")]
                )
            );
            return;
        }

        if (frameworks.Count > 1)
        {
            run.Report(
                Finding.Manual(
                    "project.dependentComputed",
                    $"{file.Path} declares TargetFramework more than once. Make sure it targets {appBaseFramework} or later, as it depends on the app project.",
                    [new Evidence(file.Path, Symbol: "TargetFramework")]
                )
            );
            return;
        }

        var framework = frameworks[0];
        if (framework.Conditional)
        {
            run.Report(
                Finding.Manual(
                    "project.dependentComputed",
                    $"{file.Path} sets TargetFramework conditionally ('{framework.Value}'). Make sure it targets {appBaseFramework} or later, as it depends on the app project.",
                    [new Evidence(file.Path, Symbol: "TargetFramework")]
                )
            );
            return;
        }

        if (framework.Value.IndexOfAny(['$', '%', '@', ';']) >= 0)
        {
            run.Report(
                Finding.Manual(
                    "project.dependentComputed",
                    $"{file.Path} sets TargetFramework from a property or expression ('{framework.Value}'). Make sure it targets {appBaseFramework} or later, as it depends on the app project.",
                    [new Evidence(file.Path, Symbol: "TargetFramework")]
                )
            );
            return;
        }

        var match = FrameworkPattern().Match(framework.Value);
        if (!match.Success)
        {
            run.Report(
                Finding.Manual(
                    "project.dependentUnsupported",
                    $"{file.Path} depends on the app project but targets '{framework.Value}'. Make sure it targets {appBaseFramework} or later.",
                    [new Evidence(file.Path, Symbol: "TargetFramework")]
                )
            );
            return;
        }

        var currentVersion = Version.Parse(match.Groups["version"].Value);
        if (currentVersion >= appVersion)
            return;

        if (project.ImportsFiles)
        {
            run.Report(
                Finding.Manual(
                    "project.dependentComputed",
                    $"{file.Path} targets {framework.Value} and imports another MSBuild file. Make sure it targets {appBaseFramework} or later, as it depends on the app project.",
                    [new Evidence(file.Path, Symbol: "TargetFramework")]
                )
            );
            return;
        }

        var desired = appBaseFramework + match.Groups["platform"].Value;
        new ProjectFileWriter(file.Edit).SetProperty("TargetFramework", desired);
        run.Report(
            Finding.Changed(
                "project.dependentMoved",
                $"{file.Path} moved from {framework.Value} to {desired}.",
                [new Evidence(file.Path, Symbol: "TargetFramework")]
            )
        );
    }

    private static bool TryReadAppFramework(ProjectFile appProject, out string baseFramework, out Version version)
    {
        baseFramework = "";
        version = new Version(0, 0);
        if (appProject.Properties.Any(property => Is(property.Name, "TargetFrameworks")))
            return false;

        var frameworks = appProject.Properties.Where(property => Is(property.Name, "TargetFramework")).ToList();
        if (frameworks.Count != 1 || frameworks[0].Conditional)
            return false;

        var match = FrameworkPattern().Match(frameworks[0].Value);
        if (!match.Success)
            return false;

        var versionText = match.Groups["version"].Value;
        baseFramework = "net" + versionText;
        version = Version.Parse(versionText);
        return true;
    }

    private static bool IsCandidatePath(AppPath path)
    {
        var segments = path.Value.Split('/');
        var folderCount = segments.Length - 1;
        if (folderCount > MaxProjectDepth)
            return false;

        for (var i = 0; i < folderCount; i++)
        {
            var folder = segments[i];
            if (
                folder.StartsWith('.')
                || string.Equals(folder, "bin", StringComparison.OrdinalIgnoreCase)
                || string.Equals(folder, "obj", StringComparison.OrdinalIgnoreCase)
            )
                return false;
        }

        return true;
    }

    private static List<(OpenFile<ProjectFileDocument> File, ProjectFile Project)> FindDependents(
        List<(OpenFile<ProjectFileDocument> File, ProjectFile Project)> candidates,
        AppPath appProjectPath
    )
    {
        var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { appProjectPath.Value };
        var dependents = new List<(OpenFile<ProjectFileDocument> File, ProjectFile Project)>();
        bool added;
        do
        {
            added = false;
            foreach (var candidate in candidates)
            {
                if (
                    !targets.Contains(candidate.File.Path.Value)
                    && ReferencesAny(candidate.File.Path, candidate.Project, targets)
                )
                {
                    targets.Add(candidate.File.Path.Value);
                    dependents.Add(candidate);
                    added = true;
                }
            }
        } while (added);

        dependents.Sort(static (left, right) => left.File.Path.CompareTo(right.File.Path));
        return dependents;
    }

    private static bool ReferencesAny(AppPath projectPath, ProjectFile project, HashSet<string> targets)
    {
        foreach (var item in project.References.Projects)
        {
            if (item.Operation != ProjectReferenceItems.Operation.Include)
                continue;

            foreach (
                var part in item.Name.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            )
            {
                if (ResolveRelativePath(projectPath, part) is { } resolved && targets.Contains(resolved))
                    return true;
            }
        }

        return false;
    }

    private static string? ResolveRelativePath(AppPath fromProject, string include)
    {
        var normalized = include.Trim().Replace('\\', '/');
        if (normalized.Length == 0 || normalized.StartsWith('/') || normalized.Contains(':'))
            return null;

        var stack = new List<string>(fromProject.Value.Split('/'));
        stack.RemoveAt(stack.Count - 1);
        foreach (var segment in normalized.Split('/'))
        {
            if (segment.Length == 0 || segment == ".")
                continue;

            if (segment == "..")
            {
                if (stack.Count == 0)
                    return null;
                stack.RemoveAt(stack.Count - 1);
            }
            else
            {
                stack.Add(segment);
            }
        }

        return stack.Count == 0 ? null : string.Join('/', stack);
    }

    private static bool Is(string name, string expected) =>
        string.Equals(name, expected, StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(
        @"^net(?<version>\d+\.\d+)(?<platform>-[a-z][a-z0-9.]*)?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        matchTimeoutMilliseconds: 1000
    )]
    private static partial Regex FrameworkPattern();
}
