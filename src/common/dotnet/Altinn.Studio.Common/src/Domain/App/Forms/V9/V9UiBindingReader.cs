using System;
using System.Collections.Generic;
using System.Text;
using System.Xml;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// Reads the process and metadata needed to check a v9 UI binding. These documents can be read alongside
/// <see cref="AppDescriptionReader"/> even when the app is partway through a change of library version.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class V9UiBindingReader : IAppSourceReader
{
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
            ReadMetadata(path, _metadataPath is null ? FormsMetadata.Parse(content) : null);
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
    public void ReadMetadata(AppFilePath path, FormsMetadata? metadata)
    {
        if (!path.Is(AppPaths.Metadata))
        {
            throw new ArgumentException("Expected the app metadata path.", nameof(path));
        }

        _dataTypes = _metadataPath is null && metadata is not null ? new DataTypeDeclarations(metadata) : null;
        _metadataPath = path;
    }

    /// <summary>Returns an immutable snapshot. Later reads cannot change a previous decision.</summary>
    public V9UiBindings Build() => new(_metadataPath, _dataTypes, _processPath, _tasks);

    private static Dictionary<string, string?>? ReadTasks(string content)
    {
        FormsProcess process;
        try
        {
            process = FormsProcess.Parse(content);
        }
        catch (XmlException)
        {
            return null;
        }

        if (!process.HasSingleProcess)
        {
            return null;
        }

        var tasks = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var task in process.Tasks)
        {
            if (task.Id is not { Length: > 0 } id || tasks.ContainsKey(id) || task.HasAmbiguousType)
            {
                return null;
            }

            tasks.Add(id, task.Type);
        }
        return tasks;
    }
}
