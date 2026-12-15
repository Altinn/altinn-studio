using System;
using System.Text;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>Changes what a v9 app reads from an application metadata file.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class V9ApplicationMetadataWriter
{
    private readonly AppFileEdit _edit;

    /// <summary>Writes into the changes being made to a document.</summary>
    public V9ApplicationMetadataWriter(AppFileEdit edit)
    {
        SerializationCompat.ThrowIfNull(edit, nameof(edit));
        _edit = edit;
    }

    /// <summary>Sets the tasks a data type belongs to, in place of what is written there, if anything.</summary>
    /// <exception cref="InvalidOperationException">
    /// The list is written more than once, or the item is not an object, so the data type did not parse.
    /// </exception>
    public void SetTaskIds(DataTypeEntry dataType, ValueList<string> taskIds) =>
        Set(dataType, V9ApplicationMetadataParser.TaskIdsName, taskIds);

    /// <summary>
    /// Sets who may contribute to a data type, under <c>allowedContributors</c>, in place of what is written there, if
    /// anything.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The list is written more than once, or the item is not an object, so the data type did not parse.
    /// </exception>
    public void SetAllowedContributors(DataTypeEntry dataType, ValueList<string> contributors) =>
        Set(dataType, V9ApplicationMetadataParser.AllowedContributorsName, contributors);

    private void Set(DataTypeEntry dataType, string name, ValueList<string> values)
    {
        SerializationCompat.ThrowIfNull(dataType, nameof(dataType));
        if (!ReferenceEquals(dataType.Document, _edit.Document))
        {
            throw new ArgumentException("The data type is not from the document being changed.", nameof(dataType));
        }

        if (dataType.Node.Type != NanoJsonType.Object)
        {
            throw new InvalidOperationException("The item is not an object.");
        }

        var json = new StringBuilder("[");
        for (int i = 0; i < values.Count; i++)
        {
            json.Append(i > 0 ? ", " : string.Empty).Append(NanoJsonEdit.Quote(values[i]));
        }

        string list = json.Append(']').ToString();
        switch (AppFileJson.Find(dataType.Node, name, out NanoJsonProperty written))
        {
            case 0:
                _edit.Json.Add(dataType.Node, name, list);
                break;
            case 1:
                _edit.Json.Replace(written.Value, list);
                break;
            default:
                throw new InvalidOperationException($"'{name}' is written more than once.");
        }
    }
}
