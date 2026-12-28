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

    /// <summary>Changes the existing process-end deletion flag of the data type, leaving the instance flag alone.</summary>
    public void SetAutoDeleteOnProcessEnd(DataTypeEntry dataType, bool enabled)
    {
        SerializationCompat.ThrowIfNull(dataType, nameof(dataType));
        if (!ReferenceEquals(dataType.Document, _edit.Document))
            throw new ArgumentException("The data type is not from the document being changed.", nameof(dataType));
        if (
            AppFileJson.Find(dataType.Node, V8ApplicationMetadataParser.AppLogicName, out var logic) != 1
            || AppFileJson.Find(logic.Value, V9ApplicationMetadataParser.AutoDeleteOnProcessEndName, out var flag) != 1
        )
            throw new InvalidOperationException("Expected one appLogic.autoDeleteOnProcessEnd flag.");
        _edit.Json.Replace(flag.Value, enabled ? "true" : "false");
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

    /// <summary>
    /// Sets the content types a data element of the type may have, in place of what is written there, if anything.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The list is written more than once, or the item is not an object, so the data type did not parse.
    /// </exception>
    public void SetAllowedContentTypes(DataTypeEntry dataType, ValueList<string> contentTypes) =>
        Set(dataType, V9ApplicationMetadataParser.AllowedContentTypesName, contentTypes);

    /// <summary>
    /// Sets how many data elements of a data type an instance must have, in place of what is written there, if
    /// anything.
    /// </summary>
    /// <exception cref="InvalidOperationException">The count is written more than once.</exception>
    public void SetMinCount(DataTypeEntry dataType, int minCount) =>
        SetValue(
            dataType,
            V9ApplicationMetadataParser.MinCountName,
            minCount.ToString(System.Globalization.CultureInfo.InvariantCulture)
        );

    /// <summary>
    /// Sets the action a user needs in order to read data elements of a data type, in place of what is written
    /// there, if anything.
    /// </summary>
    /// <exception cref="InvalidOperationException">The action is written more than once.</exception>
    public void SetActionRequiredToRead(DataTypeEntry dataType, string action) =>
        SetValue(dataType, V9ApplicationMetadataParser.ActionRequiredToReadName, Quoted(action));

    /// <summary>
    /// Sets the action a user needs in order to add, change and delete data elements of a data type, in place of
    /// what is written there, if anything.
    /// </summary>
    /// <exception cref="InvalidOperationException">The action is written more than once.</exception>
    public void SetActionRequiredToWrite(DataTypeEntry dataType, string action) =>
        SetValue(dataType, V9ApplicationMetadataParser.ActionRequiredToWriteName, Quoted(action));

    /// <summary>
    /// Adds a data type after the ones the file has: one that the app alone stores JSON in, in the tasks given, and
    /// that needs an action to read and to write.
    /// </summary>
    /// <exception cref="InvalidOperationException">The file has no one list of data types.</exception>
    public void AddAppOwnedDataType(
        string id,
        ValueList<string> taskIds,
        string actionRequiredToRead,
        string actionRequiredToWrite,
        int maxCount
    )
    {
        SerializationCompat.ThrowIfNull(id, nameof(id));
        if (
            _edit.Document is not FormsApplicationMetadataDocument document
            || AppFileJson.Find(document.Root, FormsApplicationMetadataDocument.DataTypesName, out var list) != 1
            || list.Value.Type != NanoJsonType.Array
        )
        {
            throw new InvalidOperationException("The file has no one list of data types.");
        }

        var json = new StringBuilder("{ ")
            .Append("\"id\": ")
            .Append(NanoJsonEdit.Quote(id))
            .Append(", \"allowedContentTypes\": [\"application/json\"]")
            .Append(", \"allowedContributors\": [\"app:owned\"]")
            .Append(", \"actionRequiredToRead\": ")
            .Append(Quoted(actionRequiredToRead))
            .Append(", \"actionRequiredToWrite\": ")
            .Append(Quoted(actionRequiredToWrite))
            .Append(", \"taskIds\": ")
            .Append(List(taskIds))
            .Append(", \"maxCount\": ")
            .Append(maxCount.ToString(System.Globalization.CultureInfo.InvariantCulture))
            .Append(", \"minCount\": 0 }");
        _edit.Json.AddItem(list.Value, _edit.Json.LaidOutIn(list.Value, json.ToString()));
    }

    /// <summary>
    /// Sets whether the app confirms an instance as complete when its process ends, under <c>onProcessEnd</c>, in
    /// place of what is written there, if anything.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// <c>onProcessEnd</c> or its <c>confirm</c> is written more than once, or <c>onProcessEnd</c> is not an object,
    /// so the application did not parse.
    /// </exception>
    public void SetConfirmOnProcessEnd(bool confirm)
    {
        if (_edit.Document is not FormsApplicationMetadataDocument document)
        {
            throw new InvalidOperationException("The changes are not to application metadata.");
        }

        string value = confirm ? "true" : "false";
        const string Confirm = V9ApplicationMetadataParser.ConfirmName;
        NanoJsonValue root = document.Root;
        switch (AppFileJson.Find(root, V9ApplicationMetadataParser.OnProcessEndName, out NanoJsonProperty written))
        {
            case 0:
                _edit.Json.Add(root, V9ApplicationMetadataParser.OnProcessEndName, $"{{ \"{Confirm}\": {value} }}");
                return;
            case 1 when written.Value.Type == NanoJsonType.Null:
                _edit.Json.Replace(written.Value, $"{{ \"{Confirm}\": {value} }}");
                return;
            case 1 when written.Value.Type == NanoJsonType.Object:
                switch (AppFileJson.Find(written.Value, Confirm, out NanoJsonProperty confirmed))
                {
                    case 0:
                        _edit.Json.Add(written.Value, Confirm, value);
                        return;
                    case 1:
                        _edit.Json.Replace(confirmed.Value, value);
                        return;
                }

                break;
        }

        throw new InvalidOperationException("'onProcessEnd' is not one object with one 'confirm'.");
    }

    // A list that is set to one that begins with what it says keeps what is written, and gets the rest added.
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

        string list = List(values);
        switch (AppFileJson.Find(dataType.Node, name, out NanoJsonProperty written))
        {
            case 0:
                _edit.Json.Add(dataType.Node, name, list);
                break;
            case 1 when Extends(written.Value, values):
                for (int i = written.Value.Count; i < values.Count; i++)
                {
                    _edit.Json.AddItem(written.Value, NanoJsonEdit.Quote(values[i]));
                }

                break;
            case 1:
                _edit.Json.Replace(written.Value, list);
                break;
            default:
                throw new InvalidOperationException($"'{name}' is written more than once.");
        }
    }

    private static string List(ValueList<string> values)
    {
        var json = new StringBuilder("[");
        for (int i = 0; i < values.Count; i++)
        {
            json.Append(i > 0 ? ", " : string.Empty).Append(NanoJsonEdit.Quote(values[i]));
        }

        return json.Append(']').ToString();
    }

    private static string Quoted(string value)
    {
        SerializationCompat.ThrowIfNull(value, nameof(value));
        return NanoJsonEdit.Quote(value);
    }

    private void SetValue(DataTypeEntry dataType, string name, string json)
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

        AppFileJson.Set(_edit, dataType.Node, name, json, exactCase: false);
    }

    private static bool Extends(NanoJsonValue written, ValueList<string> values)
    {
        if (written.Type != NanoJsonType.Array || written.Count == 0 || written.Count > values.Count)
        {
            return false;
        }

        int index = 0;
        foreach (NanoJsonValue item in written.EnumerateArray())
        {
            if (!item.TryGetString(out string text) || !string.Equals(text, values[index++], StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }
}
