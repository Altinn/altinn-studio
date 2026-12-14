using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration.ConditionalRenderingRules;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

internal sealed record LayoutMutationResult(int FilesChanged, int Changes);

/// <summary>
/// Owns the layout-file lifecycle for the v8-to-v9 upgrade. Layout migrations operate on the
/// already-parsed documents; this type alone discovers, decodes, serializes and proposes replacements for them.
/// </summary>
internal sealed class LayoutMigrationWorkspace
{
    private static readonly JsonSerializerOptions _jsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly List<LayoutDocument> _documents;
    private readonly List<LayoutReadFailure> _unreadableFiles;

    private LayoutMigrationWorkspace(
        string uiDirectory,
        List<LayoutDocument> documents,
        List<ManualLayout> manualLayouts,
        List<LayoutReadFailure> unreadableFiles
    )
    {
        UiDirectory = uiDirectory;
        _documents = documents;
        ManualLayouts = manualLayouts;
        _unreadableFiles = unreadableFiles;
    }

    public string UiDirectory { get; }
    public IReadOnlyList<LayoutDocument> Documents => _documents;
    internal IReadOnlyList<ManualLayout> ManualLayouts { get; }
    public IEnumerable<string> ManualConversionFiles => ManualLayouts.Select(file => file.FilePath);
    public IReadOnlyList<LayoutReadFailure> UnreadableFiles => _unreadableFiles;
    public List<UpgradeFinding> Conflicts { get; } = [];

    internal void AddBindingConflict(
        LayoutDocument document,
        string oldName,
        string newName,
        string? componentType = null
    )
    {
        var reason = componentType is not null
            ? $"Cannot rename {oldName} to {newName}: both properties exist on {componentType}"
            : $"Cannot rename '{oldName}' to '{newName}' because both properties exist. The component was left unchanged.";
        Conflicts.Add(
            UpgradeFinding.Manual(
                "layouts.bindingConflict",
                $"{document.FilePath.Replace('/', Path.DirectorySeparatorChar)}: {reason} Resolve the conflicting bindings before rerunning.",
                [
                    UpgradeEvidence.File(document.RelativePath, symbol: oldName),
                    UpgradeEvidence.File(document.RelativePath, symbol: newName),
                ]
            )
        );
    }

    internal static string? ComponentId(JsonObject component) =>
        component["id"] is JsonValue id && id.TryGetValue<string>(out var text) ? text : null;

    public static async Task<LayoutMigrationWorkspace?> Load(
        string projectFolder,
        CancellationToken cancellationToken = default
    )
    {
        var uiDirectory = ResolveUiDirectory(projectFolder);
        if (uiDirectory is null)
            return null;

        var documents = new List<LayoutDocument>();
        var manualLayouts = new List<ManualLayout>();
        var unreadableFiles = new List<LayoutReadFailure>();
        foreach (var path in FindLayoutFiles(uiDirectory))
        {
            var relative = $"{AppPaths.Ui}/{UpgradeEvidence.Relative(uiDirectory, path)}";
            if (!AppFile.TryDecodeUtf8(await File.ReadAllBytesAsync(path, cancellationToken), out var decoded))
                throw new InvalidDataException($"Save {path} as UTF-8 before upgrading.");
            var (text, hadBom) = decoded;
            JsonNode? root;
            try
            {
                root = ParsePage(text);
            }
            catch (JsonException exception)
            {
                if (ManualRuleMarker.IsPresent(text))
                    manualLayouts.Add(new ManualLayout(path, relative, text));
                else
                    unreadableFiles.Add(
                        new LayoutReadFailure(
                            path,
                            exception.Message,
                            UpgradeEvidence.File(
                                relative,
                                exception.LineNumber is { } line ? checked((int)line + 1) : 0
                            )
                        )
                    );
                continue;
            }

            if (root is null)
            {
                unreadableFiles.Add(
                    new LayoutReadFailure(path, "Layout file does not contain JSON.", UpgradeEvidence.File(relative))
                );
                continue;
            }

            documents.Add(new LayoutDocument(path, relative, text, hadBom, root));
        }

        return new LayoutMigrationWorkspace(uiDirectory, documents, manualLayouts, unreadableFiles);
    }

    internal static JsonNode? ParsePage(string text) =>
        JsonNode.Parse(
            text,
            new JsonNodeOptions { PropertyNameCaseInsensitive = false },
            new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
                AllowDuplicateProperties = false,
            }
        );

    public LayoutMutationResult Apply(Func<JsonNode, int> mutation) =>
        ApplyDocuments(document => mutation(document.Root));

    public LayoutMutationResult ApplyDocuments(Func<LayoutDocument, int> mutation)
    {
        var filesChanged = 0;
        var changes = 0;
        foreach (var document in _documents)
        {
            var changesInFile = mutation(document);
            if (changesInFile == 0)
                continue;

            document.MarkModified();
            filesChanged++;
            changes += changesInFile;
        }

        return new LayoutMutationResult(filesChanged, changes);
    }

    public IEnumerable<LayoutDocument> DocumentsIn(string layoutsDirectory) =>
        InDirectory(_documents, document => document.FilePath, layoutsDirectory);

    internal sealed record ManualLayout(string FilePath, string RelativePath, string Text);

    internal IEnumerable<ManualLayout> ManualLayoutsIn(string layoutsDirectory) =>
        InDirectory(ManualLayouts, file => file.FilePath, layoutsDirectory);

    internal IEnumerable<LayoutReadFailure> UnreadableFilesIn(string layoutsDirectory) =>
        InDirectory(_unreadableFiles, issue => issue.FilePath, layoutsDirectory);

    public bool HasUnreadableFileIn(string layoutsDirectory) => UnreadableFilesIn(layoutsDirectory).Any();

    public IReadOnlyList<WorkspaceEdit> PlanEdits(CancellationToken cancellationToken = default)
    {
        var edits = new List<WorkspaceEdit>();
        foreach (var document in _documents.Where(static document => document.IsModified))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var text = document.Root.ToJsonString(_jsonOptions);
            text = LayoutJsonComments.Restore(document.OriginalText, text);
            text = ManualRuleMarker.Render(text);
            edits.Add(AppFile.ReplaceJson(document.FilePath, text, document.OriginalText, document.HadBom));
        }
        return edits;
    }

    private static string? ResolveUiDirectory(string projectFolder)
    {
        var uiDirectory = UpgradeApp.UiDirectory(projectFolder);
        return Directory.Exists(uiDirectory) ? uiDirectory : null;
    }

    private static IEnumerable<string> FindLayoutFiles(string uiDirectory) =>
        Directory
            .EnumerateFiles(uiDirectory, "*.json", SearchOption.AllDirectories)
            .Where(path =>
                string.Equals(
                    Path.GetFileName(Path.GetDirectoryName(path)),
                    AppPaths.LayoutsFolderName,
                    StringComparison.Ordinal
                )
            )
            .Order(StringComparer.Ordinal);

    private static IEnumerable<T> InDirectory<T>(IEnumerable<T> files, Func<T, string> path, string directory)
    {
        var expected = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        return files.Where(file => Path.GetDirectoryName(Path.GetFullPath(path(file))) == expected);
    }

    internal sealed class LayoutDocument
    {
        public LayoutDocument(string filePath, string relativePath, string originalText, bool hadBom, JsonNode root)
        {
            FilePath = filePath;
            RelativePath = relativePath;
            OriginalText = originalText;
            HadBom = hadBom;
            Root = root;
        }

        public string FilePath { get; }
        public string RelativePath { get; }
        public string OriginalText { get; }
        public bool HadBom { get; }
        public JsonNode Root { get; private set; }
        public bool IsModified { get; private set; }

        public bool RequiresManualConversion { get; private set; }

        public void MarkModified(bool requiresManualConversion = false)
        {
            IsModified = true;
            RequiresManualConversion |= requiresManualConversion;
        }

        public void ReplaceRoot(JsonNode root)
        {
            Root = root;
            IsModified = true;
        }
    }
}

internal sealed record LayoutReadFailure(string FilePath, string Diagnostic, UpgradeEvidence Site);
