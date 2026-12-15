using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

/// <summary>
/// Reports app files and folders whose names differ only in case from the names v9 reads. v9 matches every name
/// case-sensitively on every operating system, the way the Linux container always did, so an app that only ran on a
/// Windows or macOS developer machine because <c>ui/settings.json</c> passed for <c>ui/Settings.json</c> stops
/// starting there too. Each finding says what to rename the entry to.
/// </summary>
/// <remarks>
/// The check lists each folder and compares ordinally, so it finds the mismatches on a case-insensitive file
/// system, where asking for the expected path would succeed. The layout it knows is the one <c>AppFilesLoader</c>
/// in the app libraries reads.
/// </remarks>
internal sealed class AppFileNameCaseDetector
{
    private const string JsonExtension = ".json";
    private const string TextResourcePrefix = "resource.";

    private const string FileNameSummary =
        "These app files and folders differ only in case from the names v9 reads, and v9 matches names "
        + "case-sensitively on every operating system, as the Linux container always did. Rename them, with git mv "
        + "on a case-insensitive file system so that git records the change:";

    private static readonly string[] _modelSuffixes =
    [
        ".schema.json",
        ".prefill.json",
        ".validation.json",
        ".calculation.json",
        ".xsd",
    ];

    private readonly UpgradeApp _app;

    public AppFileNameCaseDetector(UpgradeApp app)
    {
        _app = app;
    }

    public MigrationResult Detect()
    {
        var mismatches = new List<(UpgradeEvidence Site, string ExpectedName, bool IsFolder)>();
        var rootDirectory = _app.ProjectDirectory;
        if (!_app.DirectoryExists(rootDirectory))
        {
            return new MigrationResult();
        }

        var root = new Listing(_app, rootDirectory);
        var config = ExpectDirectory(root, AppPath.Parse(AppPaths.Config).FileName, mismatches);
        if (config is not null)
        {
            ExpectFile(config, AppPaths.MetadataFileName, mismatches);
            ExpectFile(config, AppPath.Parse(AppPaths.Assets).FileName, mismatches);
            var authorization = ExpectDirectory(config, "authorization", mismatches);
            if (authorization is not null)
            {
                ExpectFile(authorization, AppPath.Parse(AppPaths.Policy).FileName, mismatches);
            }

            var process = ExpectDirectory(config, "process", mismatches);
            if (process is not null)
            {
                ExpectFile(process, AppPath.Parse(AppPaths.Process).FileName, mismatches);
            }

            var texts = ExpectDirectory(config, AppPath.Parse(AppPaths.Texts).FileName, mismatches);
            if (texts is not null)
            {
                foreach (var name in texts.Files)
                {
                    ExpectSpelling(texts, name, TextResourcePrefix, JsonExtension, mismatches);
                }
            }
        }

        var models = ExpectDirectory(root, AppPath.Parse(AppPaths.Models).FileName, mismatches);
        if (models is not null)
        {
            foreach (var name in models.Files)
            {
                foreach (var suffix in _modelSuffixes)
                {
                    ExpectSpelling(models, name, prefix: "", suffix, mismatches);
                }
            }
        }

        var options = ExpectDirectory(root, AppPath.Parse(AppPaths.Options).FileName, mismatches);
        if (options is not null)
        {
            foreach (var name in options.Files)
            {
                ExpectSpelling(options, name, prefix: "", JsonExtension, mismatches);
            }
        }

        var ui = ExpectDirectory(root, AppPath.Parse(AppPaths.Ui).FileName, mismatches);
        if (ui is not null)
        {
            ExpectFile(ui, AppPaths.TaskSettingsFileName, mismatches);
            ExpectFile(ui, "footer.json", mismatches);
            foreach (var folderName in ui.Directories)
            {
                if (!AppPath.IsSingleSegment(folderName))
                    continue;
                var folder = ui.Directory(folderName);
                ExpectFile(folder, AppPaths.TaskSettingsFileName, mismatches);
                var layouts = ExpectDirectory(folder, AppPaths.LayoutsFolderName, mismatches);
                if (layouts is not null)
                {
                    foreach (var name in layouts.Files)
                    {
                        ExpectSpelling(layouts, name, prefix: "", JsonExtension, mismatches);
                    }
                }
            }
        }

        var wwwroot = ExpectDirectory(root, "wwwroot", mismatches);
        if (wwwroot is not null)
        {
            ExpectDirectory(wwwroot, "custom-css", mismatches);
            ExpectDirectory(wwwroot, "custom-js", mismatches);
        }

        if (mismatches.Count == 0)
        {
            return new MigrationResult();
        }

        mismatches.Sort((left, right) => left.Site.Path.CompareTo(right.Site.Path));
        var findings = new List<UpgradeFinding>(mismatches.Count + 1)
        {
            UpgradeFinding.Manual("app.fileNameCase", FileNameSummary, [.. mismatches.Select(m => m.Site)]),
        };
        foreach (var (site, expectedName, isFolder) in mismatches)
        {
            var kind = isFolder ? "folder" : "file";
            findings.Add(
                UpgradeFinding.Warning(
                    "app.fileNameCase",
                    $"{AppPaths.ProjectRelative(site.Path.Value)}: rename the {kind} to {expectedName}",
                    [site]
                )
            );
        }
        return new MigrationResult(findings: findings);
    }

    private static (UpgradeEvidence Site, string ExpectedName, bool IsFolder) Correction(
        string path,
        string expected,
        bool folder
    ) => (UpgradeEvidence.InApp(path, 0, ""), expected, folder);

    /// <summary>
    /// The folder with the exact name, or null. A folder that exists with another casing is reported, and not
    /// looked into, since v9 does not find it either.
    /// </summary>
    private static Listing? ExpectDirectory(
        Listing parent,
        string name,
        List<(UpgradeEvidence Site, string ExpectedName, bool IsFolder)> mismatches
    )
    {
        if (parent.Directories.Contains(name))
        {
            return parent.Directory(name);
        }

        var other = parent.Directories.FirstOrDefault(d => string.Equals(d, name, StringComparison.OrdinalIgnoreCase));
        if (other is not null)
        {
            mismatches.Add(Correction(parent.RelativePath(other), name, folder: true));
        }

        return null;
    }

    private static void ExpectFile(
        Listing folder,
        string name,
        List<(UpgradeEvidence Site, string ExpectedName, bool IsFolder)> mismatches
    )
    {
        if (folder.Files.Contains(name))
        {
            return;
        }

        var other = folder.Files.FirstOrDefault(f => string.Equals(f, name, StringComparison.OrdinalIgnoreCase));
        if (other is not null)
        {
            mismatches.Add(Correction(folder.RelativePath(other), name, folder: false));
        }
    }

    /// <summary>
    /// A file that would be one of the app's files if its prefix and suffix were spelled in lower case, such as
    /// <c>Resource.nb.json</c> or <c>land.JSON</c>, is reported with the spelling v9 reads.
    /// </summary>
    private static void ExpectSpelling(
        Listing folder,
        string name,
        string prefix,
        string suffix,
        List<(UpgradeEvidence Site, string ExpectedName, bool IsFolder)> mismatches
    )
    {
        if (
            name.Length <= prefix.Length + suffix.Length
            || !name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            || !name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)
        )
        {
            return;
        }

        if (name.StartsWith(prefix, StringComparison.Ordinal) && name.EndsWith(suffix, StringComparison.Ordinal))
        {
            return;
        }

        var expected = prefix + name[prefix.Length..^suffix.Length] + suffix;
        if (!folder.Files.Contains(expected))
        {
            mismatches.Add(Correction(folder.RelativePath(name), expected, folder: false));
        }
    }

    private sealed class Listing
    {
        private readonly UpgradeApp _app;
        private readonly AppPath? _directory;
        private readonly string _relativePath;

        public Listing(UpgradeApp app, AppPath? directory, string relativePath = "")
        {
            _app = app;
            _directory = directory;
            _relativePath = relativePath;
            var listing = app.ListDirectory(directory);
            Files = listing.Files;
            Directories = listing.Directories;
        }

        public IReadOnlySet<string> Files { get; }

        public IReadOnlySet<string> Directories { get; }

        public Listing Directory(string name) => new(_app, AppPath.Combine(_directory, name), RelativePath(name));

        public string RelativePath(string name) => _relativePath.Length == 0 ? name : $"{_relativePath}/{name}";
    }
}
