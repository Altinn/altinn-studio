using System;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>Changes what a v8 app reads from an application metadata file.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class V8ApplicationMetadataWriter
{
    private readonly AppFileEdit _edit;

    /// <summary>Writes into the changes being made to a document.</summary>
    public V8ApplicationMetadataWriter(AppFileEdit edit)
    {
        SerializationCompat.ThrowIfNull(edit, nameof(edit));
        _edit = edit;
    }

    /// <summary>
    /// Removes the task a data type belongs to. Returns whether one was written, which includes an empty one.
    /// </summary>
    /// <exception cref="InvalidOperationException">It is written more than once, so the data type did not parse.</exception>
    public bool RemoveTaskId(DataTypeEntry dataType) => Remove(dataType, V8ApplicationMetadataParser.TaskIdName);

    /// <summary>
    /// Removes the list of who may contribute to a data type, as v8 spells it. Returns whether one was written, which
    /// includes an empty one.
    /// </summary>
    /// <exception cref="InvalidOperationException">It is written more than once, so the data type did not parse.</exception>
    public bool RemoveAllowedContributors(DataTypeEntry dataType) =>
        Remove(dataType, V8ApplicationMetadataParser.AllowedContributorsName);

    private bool Remove(DataTypeEntry dataType, string name)
    {
        SerializationCompat.ThrowIfNull(dataType, nameof(dataType));
        if (!ReferenceEquals(dataType.Document, _edit.Document))
        {
            throw new ArgumentException("The data type is not from the document being changed.", nameof(dataType));
        }

        switch (AppFileJson.Find(dataType.Node, name, out NanoJsonProperty written))
        {
            case 0:
                return false;
            case 1:
                _edit.Json.Remove(dataType.Node, written);
                return true;
            default:
                throw new InvalidOperationException($"'{name}' is written more than once.");
        }
    }
}
