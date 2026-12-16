using System.Diagnostics.CodeAnalysis;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>
/// Indexes the app's UI folders (<c>Settings.json</c>, layout pages, raw UI files and legacy <c>layout-sets.json</c>)
/// for custom PDF layout resolution, folder copying, re-review and source layout cleanup.
/// </summary>
internal sealed class PdfUiIndex
{
    private readonly Dictionary<string, OpenFile<FormsLayoutDocument>> _layoutsByPath;
    private readonly Dictionary<string, List<(string RelativePath, RawFile File)>> _rawByFolder;
    private readonly HashSet<AppPath> _allRawPaths;
    private readonly ValueList<V8LayoutSet> _parsedSets;

    public PdfUiIndex(
        ValueList<OpenFile<FormsUiSettingsDocument>> settings,
        ValueList<OpenFile<FormsLayoutDocument>> layouts,
        ValueList<RawFile> rawFiles,
        ReadFile<FormsLayoutSetsDocument>? layoutSetsFile
    )
    {
        LayoutSetsFile = layoutSetsFile;
        SettingsByFolder = settings.ToDictionary(file => FolderOf(file.Path), StringComparer.Ordinal);
        _layoutsByPath = layouts.ToDictionary(file => file.Path.Value, StringComparer.Ordinal);
        _allRawPaths = rawFiles.Select(f => f.Path).ToHashSet();

        _rawByFolder = new Dictionary<string, List<(string RelativePath, RawFile File)>>(StringComparer.Ordinal);
        foreach (var file in rawFiles)
        {
            var (folder, relative) = SplitFolderAndRelative(file.Path);
            if (!_rawByFolder.TryGetValue(folder, out var list))
            {
                list = [];
                _rawByFolder.Add(folder, list);
            }

            list.Add((relative, file));
        }

        if (layoutSetsFile is not null)
        {
            var parser = new V8LayoutSetsParser(layoutSetsFile.Document);
            var sets = new List<V8LayoutSet>();
            foreach (var entry in layoutSetsFile.Document.Sets)
            {
                if (parser.TryParse(entry, out var set, out _))
                    sets.Add(set);
            }

            _parsedSets = [.. sets];
        }
    }

    public ReadFile<FormsLayoutSetsDocument>? LayoutSetsFile { get; }

    public Dictionary<string, OpenFile<FormsUiSettingsDocument>> SettingsByFolder { get; }

    public bool HasAnyPdfTaskFolder =>
        _rawByFolder.Keys.Any(folder => folder.StartsWith(PdfProcessPlanner.PdfTaskPrefix, StringComparison.Ordinal))
        || SettingsByFolder.Keys.Any(folder =>
            folder.StartsWith(PdfProcessPlanner.PdfTaskPrefix, StringComparison.Ordinal)
        );

    public bool FolderExists(string folderName) =>
        _rawByFolder.ContainsKey(folderName) || SettingsByFolder.ContainsKey(folderName);

    public bool FileExists(AppPath path) => _allRawPaths.Contains(path);

    public V8LayoutSet? FirstLayoutSetForTask(string taskId) =>
        _parsedSets.FirstOrDefault(set => set.Tasks.Contains(taskId));

    public string? FindDataTypeForTask(string taskId) => FindDataType(taskId, isTask: true);

    public string? FindDataTypeForLayoutSet(string layoutSetId) => FindDataType(layoutSetId, isTask: false);

    public bool TryGetLayout(
        string folderName,
        string layoutName,
        [NotNullWhen(true)] out OpenFile<FormsLayoutDocument>? file
    )
    {
        var key = $"{AppPaths.Ui}/{folderName}/{AppPaths.LayoutsFolderName}/{layoutName}.json";
        return _layoutsByPath.TryGetValue(key, out file);
    }

    public IEnumerable<(string RelativePath, byte[] Bytes)> FilesInFolder(string folderName) =>
        _rawByFolder.TryGetValue(folderName, out var list)
            ? list.Select(item => (item.RelativePath, item.File.Bytes.ToArray()))
            : [];

    public bool CanWriteFolder(string folderName, Dictionary<string, byte[]> plannedFiles)
    {
        if (!_rawByFolder.TryGetValue(folderName, out var existing))
            return true;

        foreach (var (relativePath, rawFile) in existing)
        {
            if (!plannedFiles.TryGetValue(relativePath, out var planned) || !rawFile.Bytes.Span.SequenceEqual(planned))
            {
                return false;
            }
        }

        return true;
    }

    public bool HasCopiedPage(string taskFolder, string pdfFolder, string pdfLayoutName)
    {
        if (!_rawByFolder.TryGetValue(pdfFolder, out var pdfFiles))
            return false;
        if (!_rawByFolder.TryGetValue(taskFolder, out var taskFiles))
            return false;

        var taskByRelative = taskFiles.ToDictionary(
            item => item.RelativePath,
            item => item.File,
            StringComparer.Ordinal
        );
        var pdfLayoutRelative = $"{AppPaths.LayoutsFolderName}/{pdfLayoutName}.json";
        var layoutsPrefix = $"{AppPaths.LayoutsFolderName}/";
        foreach (var (relative, file) in pdfFiles)
        {
            if (
                relative == pdfLayoutRelative
                || !relative.StartsWith(layoutsPrefix, StringComparison.Ordinal)
                || !relative.EndsWith(".json", StringComparison.Ordinal)
                || relative.IndexOf('/', layoutsPrefix.Length) >= 0
            )
            {
                continue;
            }

            if (
                taskByRelative.TryGetValue(relative, out var original)
                && file.Bytes.Span.SequenceEqual(original.Bytes.Span)
            )
            {
                return true;
            }
        }

        return false;
    }

    public AppPath? FindReference(
        string sourceFolder,
        string pdfTaskFolder,
        string pdfLayoutName,
        ValueList<CSharpSource> codeFiles
    )
    {
        var literal = $"\"{pdfLayoutName}\"";
        var sourceLayoutPath = $"{AppPaths.Ui}/{sourceFolder}/{AppPaths.LayoutsFolderName}/{pdfLayoutName}.json";
        var pdfFolderPrefix = $"{AppPaths.Ui}/{pdfTaskFolder}/";

        if (LayoutSetsFile is { } mapping && mapping.Document.Content.Value.Contains(literal, StringComparison.Ordinal))
        {
            return mapping.Path;
        }

        foreach (var list in _rawByFolder.Values)
        {
            foreach (var (_, file) in list)
            {
                var path = file.Path.Value;
                if (
                    !path.EndsWith(".json", StringComparison.Ordinal)
                    || path == sourceLayoutPath
                    || path.EndsWith($"/{AppPaths.TaskSettingsFileName}", StringComparison.Ordinal)
                    || path.StartsWith(pdfFolderPrefix, StringComparison.Ordinal)
                )
                {
                    continue;
                }

                if (
                    TextContent.TryDecode(file.Bytes.Span, out var decoded)
                    && decoded.Value.Contains(literal, StringComparison.Ordinal)
                )
                {
                    return file.Path;
                }
            }
        }

        foreach (var cs in codeFiles)
        {
            if (cs.Root.ToFullString().Contains(literal, StringComparison.Ordinal))
                return cs.Path;
        }

        return null;
    }

    public static bool IsPlainFolderName(string name) =>
        name.Length > 0 && name is not ("." or "..") && name.IndexOfAny(['/', '\\']) < 0;

    private string? FindDataType(string name, bool isTask)
    {
        if (IsPlainFolderName(name) && SettingsByFolder.TryGetValue(name, out var settingsFile))
        {
            var parser = new V9UiSettingsParser(settingsFile.Document);
            if (parser.TryParse(out var settings, out _) && !string.IsNullOrWhiteSpace(settings.DefaultDataType))
                return settings.DefaultDataType;
        }

        if (LayoutSetsFile is null)
            return null;

        var set = isTask
            ? _parsedSets.FirstOrDefault(s => s.Tasks.Contains(name))
            : _parsedSets.FirstOrDefault(s => s.Id == name);
        return string.IsNullOrWhiteSpace(set?.DataType) ? null : set.DataType;
    }

    private static string FolderOf(AppPath path) => SplitFolderAndRelative(path).Folder;

    private static (string Folder, string Relative) SplitFolderAndRelative(AppPath path)
    {
        var rest = path.Value[(AppPaths.Ui.Length + 1)..];
        var slash = rest.IndexOf('/');
        return (rest[..slash], rest[(slash + 1)..]);
    }
}
