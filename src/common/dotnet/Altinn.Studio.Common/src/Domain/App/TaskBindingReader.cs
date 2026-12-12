using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// Reads the process and metadata needed to check a UI binding. These documents can be read alongside
/// <see cref="AppDescriptionReader"/> even when the app is partway through a change of library version.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class TaskBindingReader : IAppSourceReader
{
    private static readonly XNamespace _bpmn = "http://www.omg.org/spec/BPMN/20100524/MODEL";
    private static readonly XNamespace _altinn = "http://altinn.no/process";
    private AppFilePath? _metadataPath;
    private AppFilePath? _processPath;
    private DataTypeDeclarations? _dataTypes;
    private Dictionary<string, string?>? _tasks;

    /// <inheritdoc />
    public bool Needs(AppFilePath path) => path.Is(AppPaths.Metadata) || path.Is(AppPaths.Process);

    /// <inheritdoc />
    public void Read(AppFilePath path, ReadOnlyMemory<byte> content)
    {
        try
        {
            Read(path, AppFileText.Decode(content));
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
        if (path.Is(AppPaths.Metadata))
        {
            ReadMetadata(path, _metadataPath is null ? MetadataBindings.Parse(content) : null);
        }
        else if (path.Is(AppPaths.Process))
        {
            _tasks = _processPath is null ? ReadTasks(content) : null;
            _processPath = path;
        }
    }

    /// <summary>
    /// Supplies the metadata already parsed for another operation. Use null when the file could not be read.
    /// Multiple matches, even if their contents agree, leave no unambiguous source of data type declarations.
    /// </summary>
    public void ReadMetadata(AppFilePath path, MetadataBindings? metadata)
    {
        if (!path.Is(AppPaths.Metadata))
        {
            throw new ArgumentException("Expected the app metadata path.", nameof(path));
        }

        _dataTypes = _metadataPath is null && metadata is not null ? new DataTypeDeclarations(metadata) : null;
        _metadataPath = path;
    }

    /// <summary>Returns an immutable snapshot. Later reads cannot change a previous decision.</summary>
    public TaskBindings Build() => new(_metadataPath, _dataTypes, _processPath, _tasks);

    private static Dictionary<string, string?>? ReadTasks(string content)
    {
        XElement? root;
        try
        {
            using var input = new StringReader(content);
            using var xml = XmlReader.Create(input, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
            root = XDocument.Load(xml, LoadOptions.PreserveWhitespace).Root;
        }
        catch (XmlException)
        {
            return null;
        }

        if (root is null || root.Name != _bpmn + "definitions")
        {
            return null;
        }

        var processes = root.Elements(_bpmn + "process").Take(2).ToArray();
        if (processes.Length != 1)
        {
            return null;
        }

        var tasks = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var task in processes[0].Elements())
        {
            if (task.Name != _bpmn + "task" && task.Name != _bpmn + "serviceTask")
            {
                continue;
            }

            if (task.Attribute("id")?.Value is not { Length: > 0 } id || tasks.ContainsKey(id))
            {
                return null;
            }

            var types = task.Elements(_bpmn + "extensionElements")
                .Elements(_altinn + "taskExtension")
                .Elements(_altinn + "taskType")
                .Take(2)
                .ToArray();
            if (types.Length > 1)
            {
                return null;
            }

            // The runtime resolves the exact type string against registered tasks, including custom ones.
            tasks.Add(id, types.Length == 1 ? types[0].Value : null);
        }

        return tasks;
    }
}
