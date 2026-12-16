using Altinn.Studio.Cli.UpgradeV2.Forms;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>
/// Reports app files and folders whose names differ only in case from the names v9 reads. v9 matches every name
/// case-sensitively on every operating system, as the Linux container always did, so an app that ran on a
/// case-insensitive file system because <c>ui/settings.json</c> passed for <c>ui/Settings.json</c> stops starting
/// there too.
/// </summary>
internal sealed class AppFileNameCase : IMigration
{
    private const string JsonExtension = ".json";
    private const string TextResourcePrefix = "resource.";
    private const string Code = "app.fileNameCase";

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

    private static readonly string _configName = AppPath.Parse(AppPaths.Config).FileName;
    private static readonly string _assetsName = AppPath.Parse(AppPaths.Assets).FileName;
    private static readonly string _policyName = AppPath.Parse(AppPaths.Policy).FileName;
    private static readonly string _processName = AppPath.Parse(AppPaths.Process).FileName;
    private static readonly string _textsName = AppPath.Parse(AppPaths.Texts).FileName;
    private static readonly string _modelsName = AppPath.Parse(AppPaths.Models).FileName;
    private static readonly string _optionsName = AppPath.Parse(AppPaths.Options).FileName;
    private static readonly string _uiName = AppPath.Parse(AppPaths.Ui).FileName;
    private static readonly string _webRootName = AppPath.Parse(AppPaths.WebRoot).FileName;

    public string Id => "app.appFileNameCase";
    public string Name => "App file name casing";
    public string CleanMessage => "App file and folder names match the names v9 reads";

    public void Define(MigrationBuilder migration)
    {
        // The check runs before layout moves and inspects the app's folder layout as it was before the upgrade.
        var files = migration.ReadsSource(FormsAppFiles.AppFiles);
        migration.Runs(run =>
        {
            var entries = run.Read(files);
            if (entries.Count == 0)
                return;

            var root = Folder.From(entries);
            var mismatches = new List<Mismatch>();

            if (ExpectFolder(root, _configName, mismatches) is { } config)
            {
                ExpectFile(config, AppPaths.MetadataFileName, mismatches);
                ExpectFile(config, _assetsName, mismatches);
                if (ExpectFolder(config, "authorization", mismatches) is { } authorization)
                    ExpectFile(authorization, _policyName, mismatches);

                if (ExpectFolder(config, "process", mismatches) is { } process)
                    ExpectFile(process, _processName, mismatches);

                if (ExpectFolder(config, _textsName, mismatches) is { } texts)
                {
                    foreach (var name in texts.Files)
                        ExpectSpelling(texts, name, TextResourcePrefix, JsonExtension, mismatches);
                }
            }

            if (ExpectFolder(root, _modelsName, mismatches) is { } models)
            {
                foreach (var name in models.Files)
                {
                    foreach (var suffix in _modelSuffixes)
                        ExpectSpelling(models, name, prefix: "", suffix, mismatches);
                }
            }

            if (ExpectFolder(root, _optionsName, mismatches) is { } options)
            {
                foreach (var name in options.Files)
                    ExpectSpelling(options, name, prefix: "", JsonExtension, mismatches);
            }

            if (ExpectFolder(root, _uiName, mismatches) is { } ui)
            {
                ExpectFile(ui, AppPaths.TaskSettingsFileName, mismatches);
                ExpectFile(ui, "footer.json", mismatches);
                foreach (var folder in ui.Folders.Values)
                {
                    ExpectFile(folder, AppPaths.TaskSettingsFileName, mismatches);
                    if (ExpectFolder(folder, AppPaths.LayoutsFolderName, mismatches) is { } layouts)
                    {
                        foreach (var name in layouts.Files)
                            ExpectSpelling(layouts, name, prefix: "", JsonExtension, mismatches);
                    }
                }
            }

            if (ExpectFolder(root, _webRootName, mismatches) is { } wwwroot)
            {
                ExpectFolder(wwwroot, "custom-css", mismatches);
                ExpectFolder(wwwroot, "custom-js", mismatches);
            }

            if (mismatches.Count == 0)
                return;

            mismatches.Sort(static (left, right) => left.Path.CompareTo(right.Path));
            run.Report(
                Finding.Manual(Code, FileNameSummary, [.. mismatches.Select(mismatch => new Evidence(mismatch.Path))])
            );
            foreach (var mismatch in mismatches)
            {
                var kind = mismatch.IsFolder ? "folder" : "file";
                run.Report(
                    Finding.Warning(
                        Code,
                        $"{mismatch.RelativePath}: rename the {kind} to {mismatch.ExpectedName}",
                        [new Evidence(mismatch.Path)]
                    )
                );
            }
        });
    }

    // A folder with another casing is reported and not descended into, since v9 does not find it either.
    private static Folder? ExpectFolder(Folder parent, string name, List<Mismatch> mismatches)
    {
        if (parent.Folders.TryGetValue(name, out var exact))
            return exact;

        var other = parent
            .Folders.Keys.Where(candidate => candidate.Equals(name, StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.Ordinal)
            .FirstOrDefault();
        if (other is not null)
        {
            var entry = parent.Folders[other];
            mismatches.Add(new Mismatch(entry.Path, entry.RelativePath, name, IsFolder: true));
        }

        return null;
    }

    private static void ExpectFile(Folder folder, string name, List<Mismatch> mismatches)
    {
        if (folder.Files.Contains(name))
            return;

        var other = folder
            .Files.Where(candidate => candidate.Equals(name, StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.Ordinal)
            .FirstOrDefault();
        if (other is not null)
            mismatches.Add(new Mismatch(folder.Path.Combine(other), folder.Relative(other), name, IsFolder: false));
    }

    // A file that would be one of the app's files if its prefix and suffix were spelled in lower case, such as
    // Resource.nb.json or land.JSON, is reported with the spelling v9 reads.
    private static void ExpectSpelling(
        Folder folder,
        string name,
        string prefix,
        string suffix,
        List<Mismatch> mismatches
    )
    {
        if (
            name.Length <= prefix.Length + suffix.Length
            || !name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            || !name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)
        )
            return;

        if (name.StartsWith(prefix, StringComparison.Ordinal) && name.EndsWith(suffix, StringComparison.Ordinal))
            return;

        var expected = prefix + name[prefix.Length..^suffix.Length] + suffix;
        if (!folder.Files.Contains(expected))
            mismatches.Add(new Mismatch(folder.Path.Combine(name), folder.Relative(name), expected, IsFolder: false));
    }

    private sealed record Mismatch(AppPath Path, string RelativePath, string ExpectedName, bool IsFolder);

    private sealed class Folder(AppPath path, string relativePath)
    {
        public AppPath Path { get; } = path;
        public string RelativePath { get; } = relativePath;
        public HashSet<string> Files { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, Folder> Folders { get; } = new(StringComparer.Ordinal);

        public string Relative(string name) => RelativePath.Length == 0 ? name : $"{RelativePath}/{name}";

        public static Folder From(IReadOnlyList<RawSource> files)
        {
            var rootSegment = files[0].Path.Value.Split('/')[0];
            var root = new Folder(AppPath.Parse(rootSegment), "");
            foreach (var file in files)
            {
                var segments = file.Path.Value.Split('/');
                if (segments.Length < 2)
                    continue;

                var current = root;
                for (var i = 1; i < segments.Length - 1; i++)
                {
                    var name = segments[i];
                    if (!current.Folders.TryGetValue(name, out var next))
                    {
                        next = new Folder(current.Path.Combine(name), current.Relative(name));
                        current.Folders.Add(name, next);
                    }
                    current = next;
                }
                current.Files.Add(segments[^1]);
            }
            return root;
        }
    }
}
