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

    internal static Inspection Inspect(UpgradeApp app, string targetFramework)
    {
        var projectFile =
            app.Read(app.ProjectPath)
            ?? throw new FileNotFoundException("Project file not found.", app.DisplayPath(app.ProjectPath));
        var project = LoadXml(projectFile.Bytes.ToArray());
        var frameworks = project.Descendants("TargetFramework").ToList();
        if (HasDeclarationIssue(app, project, frameworks))
            return ManualAction(
                "project.frameworkDeclaration",
                $"The app's target framework is inherited, conditional, or uses a custom import. Set one explicit, unconditional TargetFramework to {targetFramework} in the project and resolve imported framework settings manually before updating its packages, Dockerfile, and dependent projects."
            );

        var current = frameworks[0].Value.Trim();
        var currentMatch = _frameworkPattern.Match(current);
        var targetMatch = _frameworkPattern.Match(targetFramework);
        if (!currentMatch.Success || !targetMatch.Success)
        {
            return ManualAction(
                "project.nonliteralFramework",
                $"The app targets '{current}'. Set a single literal TargetFramework to {targetFramework} manually before updating its packages, Dockerfile, and dependent projects."
            );
        }

        if (Version.Parse(currentMatch.Groups["version"].Value) > Version.Parse(targetMatch.Groups["version"].Value))
        {
            return ManualAction(
                "project.newerFramework",
                $"Kept newer target framework {current}. Check its Altinn.App compatibility manually before updating its packages, Dockerfile, and dependent projects; this upgrade targets {targetFramework}."
            );
        }

        var desired = targetMatch.Groups["platform"].Success
            ? targetFramework
            : targetFramework + currentMatch.Groups["platform"].Value;
        return new Inspection(new Plan(current, desired), new MigrationResult());

        Inspection ManualAction(string code, string message)
        {
            var site = UpgradeEvidence.File(app.EvidencePath(app.ProjectPath), symbol: "TargetFramework");
            var finding = UpgradeFinding.Manual(code, message, [site]);
            return new Inspection(null, new MigrationResult(findings: [finding]));
        }
    }

    private static bool HasDeclarationIssue(UpgradeApp app, XDocument project, IReadOnlyList<XElement> frameworks)
    {
        if (frameworks.Count != 1 || project.Descendants("TargetFrameworks").Any())
            return true;
        var framework = frameworks[0];
        if (framework.Parent?.Name != "PropertyGroup" || framework.Parent.Parent != project.Root)
            return true;
        if (framework.AncestorsAndSelf().Any(element => element.Attribute("Condition") is not null))
            return true;
        return HasCustomFrameworkSetup(project) || HasImportedFrameworkSetup(app);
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

    private static bool HasImportedFrameworkSetup(UpgradeApp app)
    {
        // Only inspect the two standard directory imports up to the repository boundary.
        // Walking above the workspace would inspect unrelated directories such as /tmp or /.
        foreach (
            var imported in app.ReadNearestBuildFiles(
                [AppPaths.BuildPropsName, AppPaths.BuildTargetsName],
                stopAtRoot: true,
                searchSourceCheckout: true
            )
        )
        {
            var document = LoadXml(imported.Bytes);
            if (document.Descendants("TargetFramework").Any() || HasCustomFrameworkSetup(document))
                return true;
        }
        return false;
    }

    private static XDocument LoadXml(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes, writable: false);
        return XDocument.Load(stream);
    }
}
