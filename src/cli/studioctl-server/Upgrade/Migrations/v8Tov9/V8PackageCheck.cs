using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using Altinn.Studio.Cli.Upgrade.ProjectFile;
using Altinn.Studio.Common.Domain.App;
using NuGet.Versioning;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

/// <summary>
/// Finds the packages still built for v8 after the upgrade: an <c>Altinn.App.*</c> package the project references at
/// a v8 version, and, from the restore the build check ran, any package that depends on an <c>Altinn.App.*</c>
/// package at a v8 version. Restore resolves such a dependency to the app's v9 version, so the build succeeds, but
/// the package was compiled against v8 and can fail when it runs.
/// </summary>
internal static class V8PackageCheck
{
    private const string AppPackagePrefix = "Altinn.App.";
    private const int TargetMajor = 9;

    /// <param name="projectFile">The app's project file.</param>
    /// <param name="readRestoreResult">
    /// Whether obj/project.assets.json is from a restore of the upgraded project, which the build check runs.
    /// </param>
    /// <returns>The to-dos, and whether the restore result was read, so the transitive packages were checked.</returns>
    public static (MigrationResult Result, bool ReadRestore) Check(string projectFile, bool readRestoreResult)
    {
        var findings = new List<UpgradeFinding>();
        var references = PackageReferences(projectFile);
        var coreVersion = references.GetValueOrDefault("Altinn.App.Core")?.LastOrDefault(v => v is not null);
        var moveTo = coreVersion is null ? "the v9 version" : coreVersion;
        var reported = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (id, versions) in references)
        {
            if (IsAppPackage(id) && versions.FirstOrDefault(v => v is not null && IsBeforeV9(v)) is { } version)
            {
                reported[id] =
                    $"{id} {version} in {Path.GetFileName(projectFile)} is a v8 package. Move it to {moveTo}, the "
                    + "version of Altinn.App.Core, or remove it.";
            }
        }

        var restored = readRestoreResult ? RestoredPackages(projectFile, references) : null;
        if (restored is not null)
        {
            foreach (var (name, version, dependencies) in restored)
            {
                if (reported.ContainsKey(name))
                    continue;
                if (IsAppPackage(name) && IsBeforeV9(version))
                {
                    reported[name] =
                        $"{name} {version} is a v8 package, and the app gets it through another package. Find the "
                        + "package that brings it in, and update or remove it.";
                    continue;
                }

                foreach (var (dependency, range) in dependencies)
                {
                    if (!IsAppPackage(dependency) || !IsBeforeV9(range))
                        continue;
                    reported[name] =
                        $"{name} {version} is built for v8: it depends on {dependency} {range}. Restore gives it "
                        + $"the app's {dependency}, but the package was compiled against v8, so it can fail to build or "
                        + "to run. Update it to a version built for v9, or remove it.";
                    break;
                }
            }
        }

        foreach (var (id, text) in reported)
            findings.Add(
                UpgradeFinding.Manual("project.v8Package", text, [UpgradeEvidence.File(AppPaths.Project, 0, id)])
            );
        return (new MigrationResult(findings: findings), restored is not null);
    }

    /// <summary>The one version a version, or a range of one version such as <c>[9.0.0]</c>, gives.</summary>
    private static NuGetVersion? Pinned(string? value)
    {
        if (value is null)
            return null;
        if (NuGetVersion.TryParse(value.Trim(), out var version))
            return version;
        if (
            VersionRange.TryParse(value.Trim(), out var range)
            && range.HasLowerAndUpperBounds
            && range.IsMinInclusive
            && range.IsMaxInclusive
            && range.MinVersion == range.MaxVersion
        )
            return range.MinVersion;
        return null;
    }

    private static bool IsAppPackage(string id) => id.StartsWith(AppPackagePrefix, StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether the lowest version a version or version range allows is from before v9.</summary>
    private static bool IsBeforeV9(string versionOrRange) =>
        VersionRange.TryParse(versionOrRange, out var range) && range.MinVersion is { } min && min.Major < TargetMajor;

    /// <summary>
    /// The project's package references and the versions written on each declaration, if any. A package can be declared
    /// more than once, under different conditions.
    /// </summary>
    private static Dictionary<string, List<string?>> PackageReferences(string projectFile)
    {
        var references = new Dictionary<string, List<string?>>(StringComparer.OrdinalIgnoreCase);
        foreach (
            var reference in XDocument
                .Load(projectFile)
                .Descendants()
                .Where(e => e.Name.LocalName == "PackageReference")
        )
        {
            var version =
                reference.Attribute("Version")?.Value
                ?? reference.Elements().FirstOrDefault(e => e.Name.LocalName == "Version")?.Value;
            foreach (var id in Ids(reference))
            {
                if (!references.TryGetValue(id, out var versions))
                    references[id] = versions = [];
                versions.Add(version);
            }
        }

        return references;
    }

    /// <summary>
    /// The packages in obj/project.assets.json, with the dependencies each asked for. Null when there is none, or when
    /// it is from before the upgrade: it then asks for other versions of the project's packages than the project file
    /// does.
    /// </summary>
    private static List<(string Name, string Version, List<(string Id, string Range)> Dependencies)>? RestoredPackages(
        string projectFile,
        Dictionary<string, List<string?>> references
    )
    {
        var assetsFile = Path.Combine(Path.GetDirectoryName(projectFile) ?? "", "obj", "project.assets.json");
        if (!File.Exists(assetsFile))
            return null;

        JsonNode? assets;
        try
        {
            assets = JsonNode.Parse(File.ReadAllText(assetsFile));
        }
        catch (JsonException)
        {
            return null;
        }

        if (FailedRestore(assets) || !AsksForTheProjectsVersions(assets, projectFile, references))
            return null;

        var packages = new List<(string, string, List<(string, string)>)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var target in (assets?["targets"] as JsonObject)?.Select(t => t.Value).OfType<JsonObject>() ?? [])
        {
            foreach (var (key, library) in target)
            {
                if (library?["type"]?.GetValue<string>() != "package" || !seen.Add(key))
                    continue;
                var separator = key.IndexOf('/', StringComparison.Ordinal);
                if (separator <= 0)
                    continue;
                var dependencies = new List<(string, string)>();
                foreach (var (id, range) in library["dependencies"] as JsonObject ?? [])
                {
                    if (range?.GetValueKind() == JsonValueKind.String)
                        dependencies.Add((id, range.GetValue<string>()));
                }
                packages.Add((key[..separator], key[(separator + 1)..], dependencies));
            }
        }

        return packages;
    }

    /// <summary>
    /// Whether the restore that wrote the file failed, as when a package it asked for is not found. A failed restore
    /// can leave out what the project asks for, which cannot be told from a reference whose condition did not hold.
    /// </summary>
    private static bool FailedRestore(JsonNode? assets) =>
        (assets?["logs"] as JsonArray)?.Any(log =>
            string.Equals(log?["level"]?.GetValue<string>(), "Error", StringComparison.OrdinalIgnoreCase)
        ) == true;

    /// <summary>
    /// The packages the project references with no condition, on the reference or around it. A reference in a
    /// <c>Choose</c> has one, also under <c>Otherwise</c>, which applies only when no <c>When</c> does.
    /// </summary>
    private static HashSet<string> Unconditional(string projectFile) =>
        XDocument
            .Load(projectFile)
            .Descendants()
            .Where(e =>
                e.Name.LocalName == "PackageReference"
                && e.AncestorsAndSelf()
                    .All(a => a.Attribute("Condition") is null && a.Name.LocalName is not ("When" or "Otherwise"))
            )
            .SelectMany(Ids)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>The packages a reference includes: one, or a list separated by semicolons.</summary>
    private static IEnumerable<string> Ids(XElement reference) =>
        reference
            .Attribute("Include")
            ?.Value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        ?? [];

    /// <summary>
    /// Whether the restore asked for versions the project file now writes. A reference the restore did not see, such as
    /// one in a Release-only item group, says nothing either way; Altinn.App.Core must be there. A package declared
    /// under several conditions passes when the restore asked for one of its versions. One that applies everywhere must be
    /// there.
    /// </summary>
    private static bool AsksForTheProjectsVersions(
        JsonNode? assets,
        string projectFile,
        Dictionary<string, List<string?>> references
    )
    {
        var frameworks = (assets?["project"]?["frameworks"] as JsonObject)?.Select(f => f.Value).OfType<JsonObject>();
        var sawCore = false;
        var unconditional = Unconditional(projectFile);
        foreach (var framework in frameworks ?? [])
        {
            // A restore from before a reference that applies everywhere was added does not have it.
            if (unconditional.Any(id => framework["dependencies"]?[id] is null))
                return false;

            foreach (var (id, versions) in references)
            {
                var written = versions.Select(Pinned).OfType<NuGetVersion>().ToList();
                if (written.Count == 0)
                    continue;
                if (framework["dependencies"]?[id]?["version"]?.GetValue<string>() is not { } asked)
                    continue;
                if (
                    !VersionRange.TryParse(asked, out var range)
                    || range.MinVersion is not { } min
                    || !written.Contains(min)
                )
                    return false;
                sawCore |= string.Equals(id, "Altinn.App.Core", StringComparison.OrdinalIgnoreCase);
            }
        }

        return sawCore || !references.ContainsKey("Altinn.App.Core");
    }
}
