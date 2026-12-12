using System.Text.RegularExpressions;
using System.Xml.Linq;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

/// <summary>Plans the upgrade of the app's explicit, unconditional target framework.</summary>
internal static class AppTargetFrameworkMigration
{
    private static readonly Regex _frameworkPattern = new(
        @"^net(?<version>\d+\.\d+)(?<platform>-[a-z][a-z0-9.]*)?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        TimeSpan.FromSeconds(1)
    );

    internal sealed record Plan(string CurrentFramework, string TargetFramework);

    internal sealed record Inspection(Plan? Plan, MigrationResult Result);

    internal static Inspection Inspect(
        string projectFile,
        string targetFramework,
        string projectPath = AppPaths.Project
    )
    {
        var project = XDocument.Load(projectFile);
        var frameworks = project.Descendants("TargetFramework").ToList();
        if (DeclarationIssue(projectFile, project, frameworks) is { } issue)
            return ManualAction("project.frameworkDeclaration", new FrameworkDeclaration(issue, targetFramework));

        var current = frameworks[0].Value.Trim();
        var currentMatch = _frameworkPattern.Match(current);
        var targetMatch = _frameworkPattern.Match(targetFramework);
        if (!currentMatch.Success || !targetMatch.Success)
        {
            return ManualAction("project.nonliteralFramework", new FrameworkTarget(current, targetFramework));
        }

        if (Version.Parse(currentMatch.Groups["version"].Value) > Version.Parse(targetMatch.Groups["version"].Value))
        {
            return ManualAction("project.newerFramework", new FrameworkTarget(current, targetFramework));
        }

        var desired = targetMatch.Groups["platform"].Success
            ? targetFramework
            : targetFramework + currentMatch.Groups["platform"].Value;
        return new Inspection(new Plan(current, desired), new MigrationResult());

        Inspection ManualAction(string code, UpgradeDetail detail)
        {
            var site = ProjectEvidence.File(projectPath, symbol: "TargetFramework");
            var finding = UpgradeFinding.Manual(code, detail, site.Path, [site]);
            return new Inspection(null, new MigrationResult(findings: [finding]));
        }
    }

    private static FrameworkDeclarationIssue? DeclarationIssue(
        string projectFile,
        XDocument project,
        IReadOnlyList<XElement> frameworks
    )
    {
        if (frameworks.Count > 1 || project.Descendants("TargetFrameworks").Any())
            return FrameworkDeclarationIssue.Multiple;
        if (frameworks.Count == 0)
            return FrameworkDeclarationIssue.Missing;
        var framework = frameworks[0];
        if (framework.Parent?.Name != "PropertyGroup" || framework.Parent.Parent != project.Root)
            return FrameworkDeclarationIssue.UnsupportedLocation;
        if (framework.AncestorsAndSelf().Any(element => element.Attribute("Condition") is not null))
            return FrameworkDeclarationIssue.Conditional;
        if (HasCustomFrameworkSetup(project))
            return FrameworkDeclarationIssue.CustomImport;
        return HasImportedFrameworkSetup(projectFile) ? FrameworkDeclarationIssue.ImportedFramework : null;
    }

    internal static string BaseFramework(string framework) =>
        "net" + _frameworkPattern.Match(framework).Groups["version"].Value;

    private static bool HasCustomFrameworkSetup(XDocument document) =>
        document
            .Descendants()
            .Any(element =>
                element.Name.LocalName
                    is "TargetFrameworks"
                        or "Import"
                        or "DirectoryBuildPropsPath"
                        or "DirectoryBuildTargetsPath"
                        or "ImportDirectoryBuildProps"
                        or "ImportDirectoryBuildTargets"
            );

    private static bool HasImportedFrameworkSetup(string projectFile)
    {
        // Only inspect the two standard directory imports. Custom imports require manual action;
        // interpreting their paths and conditions would amount to evaluating MSBuild again.
        foreach (var fileName in new[] { "Directory.Build.props", "Directory.Build.targets" })
        {
            for (
                var directory = Path.GetDirectoryName(Path.GetFullPath(projectFile));
                directory is not null;
                directory = Path.GetDirectoryName(directory)
            )
            {
                var path = Path.Combine(directory, fileName);
                if (!File.Exists(path))
                    continue;
                var document = XDocument.Load(path);
                if (document.Descendants("TargetFramework").Any() || HasCustomFrameworkSetup(document))
                    return true;
                break;
            }
        }
        return false;
    }
}
