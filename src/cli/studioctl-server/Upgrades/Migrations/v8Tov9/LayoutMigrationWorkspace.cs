using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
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
    private readonly List<string> _manualConversionFiles;
    private readonly List<LayoutReadFailure> _unreadableFiles;

    private LayoutMigrationWorkspace(
        string uiDirectory,
        List<LayoutDocument> documents,
        List<string> manualConversionFiles,
        List<LayoutReadFailure> unreadableFiles
    )
    {
        UiDirectory = uiDirectory;
        _documents = documents;
        _manualConversionFiles = manualConversionFiles;
        _unreadableFiles = unreadableFiles;
    }

    public string UiDirectory { get; }
    public IReadOnlyList<LayoutDocument> Documents => _documents;
    public IReadOnlyList<string> ManualConversionFiles => _manualConversionFiles;
    public IReadOnlyList<LayoutReadFailure> UnreadableFiles => _unreadableFiles;
    public List<UpgradeFinding> Conflicts { get; } = [];

    public static async Task<LayoutMigrationWorkspace?> Load(
        string projectFolder,
        CancellationToken cancellationToken = default
    )
    {
        var uiDirectory = ResolveUiDirectory(projectFolder);
        if (uiDirectory is null)
            return null;

        var documents = new List<LayoutDocument>();
        var manualConversionFiles = new List<string>();
        var unreadableFiles = new List<LayoutReadFailure>();
        foreach (var path in FindLayoutFiles(uiDirectory))
        {
            var relative = $"{AppPaths.Ui}/{UpgradeEvidence.Relative(uiDirectory, path)}";
            var (text, hadBom) = Utf8TextFile.Decode(await File.ReadAllBytesAsync(path, cancellationToken));
            JsonNode? root;
            try
            {
                root = JsonNode.Parse(
                    text,
                    new JsonNodeOptions { PropertyNameCaseInsensitive = false },
                    new JsonDocumentOptions
                    {
                        CommentHandling = JsonCommentHandling.Skip,
                        AllowTrailingCommas = true,
                        AllowDuplicateProperties = false,
                    }
                );
            }
            catch (JsonException exception)
            {
                if (text.Contains("MANUAL CONVERSION REQUIRED", StringComparison.Ordinal))
                    manualConversionFiles.Add(path);
                else
                    unreadableFiles.Add(
                        new LayoutReadFailure(
                            path,
                            LayoutJsonFailure.From(exception),
                            LayoutJsonFailure.Site(relative, exception)
                        )
                    );
                continue;
            }

            if (root is null)
                throw new JsonException($"Layout file does not contain JSON: {path}");

            documents.Add(new LayoutDocument(path, relative, text, hadBom, root));
        }

        return new LayoutMigrationWorkspace(uiDirectory, documents, manualConversionFiles, unreadableFiles);
    }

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

    public IEnumerable<LayoutDocument> DocumentsIn(string layoutsDirectory)
    {
        var expected = Path.GetFullPath(layoutsDirectory).TrimEnd(Path.DirectorySeparatorChar);
        return _documents.Where(document =>
            string.Equals(
                Path.GetDirectoryName(Path.GetFullPath(document.FilePath))?.TrimEnd(Path.DirectorySeparatorChar),
                expected,
                StringComparison.Ordinal
            )
        );
    }

    public bool HasManualConversionFileIn(string layoutsDirectory)
    {
        var expected = Path.GetFullPath(layoutsDirectory).TrimEnd(Path.DirectorySeparatorChar);
        return _manualConversionFiles.Any(path =>
            string.Equals(
                Path.GetDirectoryName(Path.GetFullPath(path))?.TrimEnd(Path.DirectorySeparatorChar),
                expected,
                StringComparison.Ordinal
            )
        );
    }

    public bool HasUnreadableFileIn(string layoutsDirectory) =>
        IsPathInDirectory(_unreadableFiles.Select(issue => issue.FilePath), layoutsDirectory);

    public IReadOnlyList<DocumentEdit> PlanEdits(CancellationToken cancellationToken = default)
    {
        var edits = new List<DocumentEdit>();
        foreach (var document in _documents.Where(static document => document.IsModified))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var text = document.Root.ToJsonString(_jsonOptions);
            text = LayoutJsonComments.Restore(document.OriginalText, text);
            text = document.AddManualConversionComments(text);
            edits.Add(Utf8TextFile.ReplaceJson(document.FilePath, text, document.OriginalText, document.HadBom));
        }
        return edits;
    }

    private static string? ResolveUiDirectory(string projectFolder)
    {
        var uiDirectory = AppFiles.UiDirectory(projectFolder);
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

    private static bool IsPathInDirectory(IEnumerable<string> paths, string directory)
    {
        var expected = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar);
        return paths.Any(path =>
            string.Equals(
                Path.GetDirectoryName(Path.GetFullPath(path))?.TrimEnd(Path.DirectorySeparatorChar),
                expected,
                StringComparison.Ordinal
            )
        );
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

        public string AddManualConversionComments(string jsonText)
        {
            if (!jsonText.Contains("__MANUAL_CONVERSION_REQUIRED_", StringComparison.Ordinal))
                return jsonText;

            var lines = jsonText.Split('\n');
            var output = new List<string>(lines.Length);
            foreach (var line in lines)
            {
                var trimmed = line.TrimStart();
                var isArrayValue = trimmed.StartsWith("\"__MANUAL_CONVERSION_REQUIRED_", StringComparison.Ordinal);
                var isHiddenProperty = trimmed.StartsWith(
                    "\"hidden\": \"__MANUAL_CONVERSION_REQUIRED_",
                    StringComparison.Ordinal
                );
                if (!isArrayValue && !isHiddenProperty)
                {
                    output.Add(line);
                    continue;
                }

                var markerStart =
                    line.IndexOf("__MANUAL_CONVERSION_REQUIRED_", StringComparison.Ordinal)
                    + "__MANUAL_CONVERSION_REQUIRED_".Length;
                var markerEnd = line.IndexOf("__\"", markerStart, StringComparison.Ordinal);
                var ruleId = markerEnd > markerStart ? line[markerStart..markerEnd] : "unknown";
                var indent = line[..(line.Length - line.TrimStart().Length)];
                output.Add($"{indent}/* TODO: MANUAL CONVERSION REQUIRED for legacy rule '{ruleId}'.");
                output.Add($"{indent}   Use _conversionFailureInfo above to finish the conversion, then remove it.");
                output.Add($"{indent}   Replace MANUAL_CONVERSION_REQUIRED with a valid hidden expression.");
                output.Add($"{indent}   Remove this rule from RuleConfiguration.json before rerunning the upgrade.");
                output.Add($"{indent}*/");
                var trailingComma = line.TrimEnd().EndsWith(',') ? "," : "";
                output.Add(
                    isArrayValue
                        ? $"{indent}MANUAL_CONVERSION_REQUIRED{trailingComma}"
                        : $"{indent}\"hidden\": MANUAL_CONVERSION_REQUIRED{trailingComma}"
                );
            }

            return string.Join("\n", output);
        }
    }
}

internal sealed record LayoutReadFailure(string FilePath, LayoutJsonFailure Failure, UpgradeEvidence Site);
