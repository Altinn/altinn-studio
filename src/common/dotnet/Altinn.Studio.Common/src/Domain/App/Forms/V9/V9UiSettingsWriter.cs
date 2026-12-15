using System;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// Writes the settings of a folder of pages of a v9 app into an <see cref="AppFileEdit"/> of a
/// <see cref="FormsUiSettingsDocument"/>. Everything it does not change stays as written.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class V9UiSettingsWriter
{
    private readonly AppFileEdit _edit;

    /// <summary>A writer into the changes of one document.</summary>
    public V9UiSettingsWriter(AppFileEdit edit)
    {
        SerializationCompat.ThrowIfNull(edit, nameof(edit));
        _edit = edit;
    }

    private FormsUiSettingsDocument Document =>
        _edit.Document as FormsUiSettingsDocument
        ?? throw new InvalidOperationException("The changes are not to the settings of a folder of pages.");

    /// <summary>Sets the data type the pages of the folder fill in.</summary>
    public void SetDefaultDataType(string dataType) => Set(V9UiSettingsParser.DefaultDataTypeName, dataType);

    /// <summary>Sets what kind of pages the folder has, such as <c>subform</c>.</summary>
    public void SetType(string type) => Set(V9UiSettingsParser.TypeName, type);

    private void Set(string name, string value)
    {
        SerializationCompat.ThrowIfNull(value, nameof(value));
        string json = NanoJsonEdit.Quote(value);
        switch (AppFileJson.Find(Document.Root, name, out NanoJsonProperty written, exactCase: false))
        {
            case 0:
                _edit.Json.Add(Document.Root, name, json);
                break;
            case 1:
                _edit.Json.Replace(written.Value, json);
                break;
            default:
                throw new InvalidOperationException(
                    $"'{name}' is written more than once, so the settings did not parse."
                );
        }
    }
}
