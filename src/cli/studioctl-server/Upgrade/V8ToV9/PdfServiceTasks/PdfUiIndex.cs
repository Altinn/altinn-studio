using System.Diagnostics.CodeAnalysis;
using Altinn.Studio.Cli.Upgrade.Forms;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9;

/// <summary>
/// Indexes the app's UI folders (<c>Settings.json</c>, layout pages, raw UI files and legacy <c>layout-sets.json</c>)
/// for custom PDF layout resolution, folder copying, re-review and source layout cleanup.
/// </summary>
internal sealed class PdfUiIndex
{
    private readonly Dictionary<string, OpenFile<FormsLayoutDocument>> _layoutsByPath;
    private readonly ILookup<string, (string RelativePath, RawFile File)> _rawByFolder;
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
        SettingsByFolder = settings.ToDictionary(file => UiPaths.Split(file.Path).Folder, StringComparer.Ordinal);
        _layoutsByPath = layouts.ToDictionary(file => file.Path.Value, StringComparer.Ordinal);
        _allRawPaths = rawFiles.Select(f => f.Path).ToHashSet();

        _rawByFolder = rawFiles
            .Select(file => (Path: UiPaths.Split(file.Path), File: file))
            .ToLookup(pair => pair.Path.Folder, pair => (pair.Path.Relative, pair.File), StringComparer.Ordinal);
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
        _rawByFolder.Any(folder => folder.Key.StartsWith(PdfProcessPlanner.PdfTaskPrefix, StringComparison.Ordinal));

    public bool FolderExists(string folderName) => _rawByFolder.Contains(folderName);

    public bool FileExists(AppPath path) => _allRawPaths.Contains(path);

    public V8LayoutSet? FirstLayoutSetForTask(string taskId) =>
        _parsedSets.FirstOrDefault(set => set.Tasks.Contains(taskId));

    // While the v8 mapping exists, a folder named after the task can block the move and belong to another layout set.
    public string? FindDataTypeForTask(string taskId) =>
        LayoutSetsFile is null ? FolderDataType(taskId) : LayoutSetDataType(FirstLayoutSetForTask(taskId));

    public string? FindDataTypeForLayoutSet(string layoutSetId) =>
        FolderDataType(layoutSetId) ?? LayoutSetDataType(_parsedSets.FirstOrDefault(s => s.Id == layoutSetId));

    public bool TryGetLayout(
        string folderName,
        string layoutName,
        [NotNullWhen(true)] out OpenFile<FormsLayoutDocument>? file
    )
    {
        var key = UiPaths.Layout(folderName, layoutName);
        return _layoutsByPath.TryGetValue(key, out file);
    }

    public IEnumerable<(string RelativePath, byte[] Bytes)> FilesInFolder(string folderName) =>
        _rawByFolder[folderName].Select(item => (item.RelativePath, item.File.Bytes.ToArray()));

    public bool CanWriteFolder(string folderName, Dictionary<string, byte[]> plannedFiles)
    {
        foreach (var (relativePath, rawFile) in _rawByFolder[folderName])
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
        var taskByRelative = _rawByFolder[taskFolder]
            .ToDictionary(item => item.RelativePath, item => item.File, StringComparer.Ordinal);
        var pdfLayoutRelative = $"{AppPaths.LayoutsFolderName}/{pdfLayoutName}.json";
        var layoutsPrefix = $"{AppPaths.LayoutsFolderName}/";
        foreach (var (relative, file) in _rawByFolder[pdfFolder])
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
        var sourceLayoutPath = UiPaths.Layout(sourceFolder, pdfLayoutName);
        var pdfFolderPrefix = $"{AppPaths.Ui}/{pdfTaskFolder}/";

        foreach (var list in _rawByFolder)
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

    private string? FolderDataType(string name)
    {
        if (IsPlainFolderName(name) && SettingsByFolder.TryGetValue(name, out var settingsFile))
        {
            var parser = new V9UiSettingsParser(settingsFile.Document);
            if (parser.TryParse(out var settings, out _) && !string.IsNullOrWhiteSpace(settings.DefaultDataType))
                return settings.DefaultDataType;
        }

        return null;
    }

    private static string? LayoutSetDataType(V8LayoutSet? set) =>
        string.IsNullOrWhiteSpace(set?.DataType) ? null : set.DataType;
}
