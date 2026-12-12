using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Nodes;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.StudioctlServer.Upgrades.Migrations.v8Tov9.LayoutSetsMigration;

internal sealed record LayoutSet(string Id, string? DataType, string? Type, bool IsSubform, IReadOnlyList<string> Tasks)
{
    public IReadOnlyList<string> Destinations { get; } = IsSubform || Tasks.Count == 0 ? [Id] : Tasks;
}

/// <summary>Reads the v8 UI mapping and references from layouts without resolving any paths on disk.</summary>
internal static class LayoutSetReader
{
    private static readonly JsonDocumentOptions _options = TaskUiSettings.JsonOptions with
    {
        AllowDuplicateProperties = false,
    };

    internal static JsonObject? ReadObject(byte[] file) =>
        JsonNode.Parse(Utf8TextFile.Decode(file).Text, documentOptions: _options) as JsonObject;

    internal static LayoutSet? ReadSet(JsonNode? item, IReadOnlySet<string> subforms)
    {
        if (item is not JsonObject obj || !TryString(obj["id"], out var id) || !ValidFolder(id))
            return null;
        if (obj["tasks"] is not (null or JsonArray))
            return null;
        var tasks = new List<string>();
        if (obj["tasks"] is JsonArray taskIds)
        {
            foreach (var node in taskIds)
            {
                if (!TryString(node, out var task) || !ValidFolder(task))
                    return null;
                tasks.Add(task);
            }
        }
        if (!TryString(obj["type"], out var type) || !TryString(obj["dataType"], out var dataType))
            return null;
        bool subform = subforms.Contains(id) || string.Equals(type, "subform", StringComparison.OrdinalIgnoreCase);
        return new LayoutSet(id, dataType, type, subform, tasks.Distinct(StringComparer.Ordinal).ToList());
    }

    private static bool TryString(JsonNode? node, out string? value)
    {
        value = null;
        return node is null || (node is JsonValue scalar && scalar.TryGetValue(out value));
    }

    // Check the portable names even on Linux, since the result may later be checked out on Windows.
    private static bool ValidFolder([NotNullWhen(true)] string? id) =>
        !string.IsNullOrWhiteSpace(id)
        && TaskUiSettings.IsPlainFolderName(id)
        && !id.EndsWith('.')
        && !id.EndsWith(' ')
        && !id.Any(char.IsControl)
        && id.IndexOfAny([':', '*', '?', '"', '<', '>', '|']) < 0
        && !Reserved(id)
        && !id.Equals(AppPaths.TaskSettingsFileName, StringComparison.OrdinalIgnoreCase)
        && !id.Equals(AppPaths.LayoutSetsFileName, StringComparison.OrdinalIgnoreCase);

    private static bool Reserved(string name)
    {
        // The checkout excludes these folders, so writing one would lose the replacement on publication.
        var upper = name.ToUpperInvariant();
        if (upper is ".GIT" or ".VS" or "BIN" or "OBJ")
            return true;
        var stem = upper.Split('.')[0].TrimEnd();
        return stem
            is "CON"
                or "PRN"
                or "AUX"
                or "NUL"
                or ['L', 'P', 'T', >= '1' and <= '9']
                or ['C', 'O', 'M', >= '1' and <= '9'];
    }

    internal static HashSet<string> SubformReferences(IEnumerable<byte[]> layouts)
    {
        var found = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in layouts)
        {
            try
            {
                if (ReadObject(file)?["data"] is JsonObject data && data["layout"] is JsonArray layout)
                    FindReferences(layout, found);
            }
            catch (Exception ex) when (ex is JsonException or System.Text.DecoderFallbackException)
            {
                // A file with a .json extension in this folder need not be a layout.
            }
        }
        return found;
    }

    private static void FindReferences(JsonNode? node, HashSet<string> found)
    {
        switch (node)
        {
            case JsonArray array:
                foreach (var item in array)
                    FindReferences(item, found);
                break;
            case JsonObject obj:
                if (
                    TryString(obj["type"], out var type)
                    && string.Equals(type, "Subform", StringComparison.OrdinalIgnoreCase)
                    && TryString(obj["layoutSet"], out var id)
                    && !string.IsNullOrWhiteSpace(id)
                )
                    found.Add(id);

                foreach (var (_, child) in obj)
                    FindReferences(child, found);
                break;
        }
    }
}
