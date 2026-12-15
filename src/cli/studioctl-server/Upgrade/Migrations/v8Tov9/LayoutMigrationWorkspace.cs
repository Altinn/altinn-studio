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
        UpgradeApp app,
        AppPath uiPath,
        List<LayoutDocument> documents,
        List<ManualLayout> manualLayouts,
        List<LayoutReadFailure> unreadableFiles
    )
    {
        App = app;
        UiPath = uiPath;
        _documents = documents;
        ManualLayouts = manualLayouts;
        _unreadableFiles = unreadableFiles;
    }

    internal UpgradeApp App { get; }
    public AppPath UiPath { get; }
    public IReadOnlyList<LayoutDocument> Documents => _documents;
    internal IReadOnlyList<ManualLayout> ManualLayouts { get; }
    public IEnumerable<AppPath> ManualConversionFiles => ManualLayouts.Select(file => file.Path);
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
                $"{document.DisplayPath}: {reason} Resolve the conflicting bindings before rerunning.",
                [
                    UpgradeEvidence.File(document.EvidencePath, symbol: oldName),
                    UpgradeEvidence.File(document.EvidencePath, symbol: newName),
                ]
            )
        );
    }

    internal static string? ComponentId(JsonObject component) =>
        component["id"] is JsonValue id && id.TryGetValue<string>(out var text) ? text : null;

    public static async Task<LayoutMigrationWorkspace?> Load(
        UpgradeApp app,
        CancellationToken cancellationToken = default
    )
    {
        var uiPath = app.UiPath;
        if (!app.DirectoryExists(uiPath))
            return null;

        var documents = new List<LayoutDocument>();
        var manualLayouts = new List<ManualLayout>();
        var unreadableFiles = new List<LayoutReadFailure>();
        foreach (var path in FindLayoutFiles(app, uiPath))
        {
            var file = await app.Read(path, cancellationToken);
            if (file is null)
                continue;
            var observedPath = file.Path;
            var evidencePath = app.EvidencePath(observedPath);
            var displayPath = app.DisplayPath(observedPath);
            if (!file.TryDecodeUtf8(out var decoded))
                throw new InvalidDataException($"Save {displayPath} as UTF-8 before upgrading.");
            var (text, hadBom) = decoded;
            JsonNode? root;
            try
            {
                root = ParsePage(text);
            }
            catch (JsonException exception)
            {
                if (ManualRuleMarker.IsPresent(text))
                    manualLayouts.Add(new ManualLayout(observedPath, evidencePath, text));
                else
                    unreadableFiles.Add(
                        new LayoutReadFailure(
                            observedPath,
                            exception.Message,
                            UpgradeEvidence.File(
                                evidencePath,
                                exception.LineNumber is { } line ? checked((int)line + 1) : 0
                            )
                        )
                    );
                continue;
            }

            if (root is null)
            {
                unreadableFiles.Add(
                    new LayoutReadFailure(
                        observedPath,
                        "Layout file does not contain JSON.",
                        UpgradeEvidence.File(evidencePath)
                    )
                );
                continue;
            }

            documents.Add(new LayoutDocument(observedPath, evidencePath, displayPath, text, hadBom, root));
        }

        return new LayoutMigrationWorkspace(app, uiPath, documents, manualLayouts, unreadableFiles);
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

    public IEnumerable<LayoutDocument> DocumentsIn(AppPath layoutsDirectory) =>
        InDirectory(_documents, document => document.Path, layoutsDirectory);

    internal sealed record ManualLayout(AppPath Path, AppPath EvidencePath, string Text)
    {
        public string RelativePath => EvidencePath.Value;
    }

    public IReadOnlyList<ManualLayout> ManualLayoutsIn(AppPath layoutsDirectory) =>
        InDirectory(ManualLayouts, file => file.Path, layoutsDirectory).ToArray();

    internal IEnumerable<LayoutReadFailure> UnreadableFilesIn(AppPath layoutsDirectory) =>
        InDirectory(_unreadableFiles, issue => issue.Path, layoutsDirectory);

    public bool HasUnreadableFileIn(AppPath layoutsDirectory) => UnreadableFilesIn(layoutsDirectory).Any();

    public IReadOnlyList<WorkspaceEdit> PlanEdits(CancellationToken cancellationToken = default)
    {
        var edits = new List<WorkspaceEdit>();
        foreach (var document in _documents.Where(static document => document.IsModified))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var text = document.Root.ToJsonString(_jsonOptions);
            text = LayoutJsonComments.Restore(document.OriginalText, text);
            text = ManualRuleMarker.Render(text);
            edits.Add(AppFile.ReplaceJson(document.Path, text, document.OriginalText, document.HadBom));
        }
        return edits;
    }

    private static IEnumerable<AppPath> FindLayoutFiles(UpgradeApp app, AppPath uiPath) =>
        app.EnumerateFiles(uiPath, "*.json", recursive: true, skipBuildOutput: false)
            .Where(path =>
                path.Parent is { } parent
                && string.Equals(parent.FileName, AppPaths.LayoutsFolderName, StringComparison.Ordinal)
            );

    private IEnumerable<T> InDirectory<T>(IEnumerable<T> files, Func<T, AppPath> path, AppPath directory) =>
        files.Where(file =>
            path(file).Parent is { } parent && string.Equals(parent.Value, directory.Value, App.PathComparison)
        );

    internal sealed class LayoutDocument
    {
        public LayoutDocument(
            AppPath path,
            AppPath evidencePath,
            string displayPath,
            string originalText,
            bool hadBom,
            JsonNode root
        )
        {
            Path = path;
            EvidencePath = evidencePath;
            DisplayPath = displayPath;
            OriginalText = originalText;
            HadBom = hadBom;
            Root = root;
        }

        public AppPath Path { get; }
        public AppPath EvidencePath { get; }
        public string RelativePath => EvidencePath.Value;
        public string DisplayPath { get; }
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

internal sealed record LayoutReadFailure(AppPath Path, string Message, UpgradeEvidence Evidence)
{
    internal UpgradeEvidence Site => Evidence;
}
