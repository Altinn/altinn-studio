using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Common.AppEditing;

/// <summary>
/// The optional process and data model facts needed to edit a task's UI. Feed this reader alongside
/// <see cref="AppDescriptionReader"/> when editing. It also works during a partial conversion between app versions.
/// </summary>
public sealed class TaskBindingReader : IAppSourceReader
{
    /// <summary>The process definition relative to the repository root.</summary>
    public const string Process = "App/config/process/process.bpmn";

    /// <summary>The metadata declaring the app's data types.</summary>
    public const string Metadata = "App/config/applicationmetadata.json";

    private static readonly UTF8Encoding _utf8 = new(false, true);
    private AppFilePath? _metadataPath;
    private AppFilePath? _processPath;
    private DataTypeDeclarations? _dataTypes;
    private FrozenDictionary<string, string>? _tasks;

    /// <inheritdoc />
    public bool Needs(AppFilePath path) => path.Is(Metadata) || path.Is(Process);

    /// <inheritdoc />
    public void Read(AppFilePath path, ReadOnlyMemory<byte> content)
    {
        try
        {
            Read(path, _utf8.GetString(content.Span));
        }
        catch (DecoderFallbackException)
        {
            Read(path, string.Empty);
        }
    }

    /// <inheritdoc />
    public void Read(AppFilePath path, string content)
    {
        content = content.TrimStart('\uFEFF');
        if (path.Is(Metadata))
        {
            _dataTypes = _metadataPath is null ? ReadDataTypes(content) : null;
            _metadataPath = path;
        }
        else if (path.Is(Process))
        {
            _tasks = _processPath is null ? ReadTasks(content) : null;
            _processPath = path;
        }
    }

    /// <summary>Returns an immutable snapshot. Later reads cannot change a previous decision.</summary>
    public TaskBindings Build() => new(_metadataPath, _dataTypes, _processPath, _tasks);

    private static DataTypeDeclarations? ReadDataTypes(string content)
    {
        try
        {
            using var metadata = JsonDocument.Parse(
                content,
                new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }
            );
            var dataTypes = Property(metadata.RootElement, "dataTypes");
            if (dataTypes.ValueKind != JsonValueKind.Array)
                return null;
            var entries = new List<string>(dataTypes.GetArrayLength());
            foreach (var entry in dataTypes.EnumerateArray())
            {
                var id = Property(entry, "id");
                if (id.ValueKind != JsonValueKind.String || id.GetString() is not { Length: > 0 } value)
                    return null;
                entries.Add(value);
            }

            var ids = entries.ToFrozenSet(StringComparer.Ordinal);
            if (ids.Count == entries.Count)
                return new(ids, []);

            var duplicates = entries
                .Index()
                .GroupBy(entry => entry.Item, StringComparer.Ordinal)
                .Where(group => group.Count() > 1)
                .Select(group => new DuplicateDataType(group.Key, [.. group.Select(entry => entry.Index)]));
            return new(ids, [.. duplicates]);
        }
        catch (JsonException)
        {
            return null;
        }

        // App metadata property names are case-insensitive. The last occurrence wins.
        static JsonElement Property(JsonElement node, string name) =>
            node.ValueKind == JsonValueKind.Object
                ? node.EnumerateObject()
                    .LastOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                    .Value
                : default;
    }

    private static FrozenDictionary<string, string>? ReadTasks(string content)
    {
        XNamespace altinn = "http://altinn.no/process";
        try
        {
            using var input = new System.IO.StringReader(content);
            using var xml = XmlReader.Create(input, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
            var processes = XDocument
                .Load(xml)
                .Root?.Elements()
                .Where(e => e.Name.LocalName == "process")
                .Take(2)
                .ToArray();
            if (processes is not [var process])
                return null;

            var tasks = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var task in process.Elements())
            {
                if (task.Attribute("id")?.Value is not { Length: > 0 } id)
                    continue;
                var types = task.Elements(task.Name.Namespace + "extensionElements")
                    .Elements(altinn + "taskExtension")
                    .Elements(altinn + "taskType")
                    .Take(2)
                    .ToArray();
                if (
                    types.Length > 1
                    || (types is [var type] && !tasks.TryAdd(id, type.Value.Trim().ToUpperInvariant()))
                )
                    return null;
            }
            return tasks.ToFrozenDictionary(StringComparer.Ordinal);
        }
        catch (XmlException)
        {
            return null;
        }
    }
}
