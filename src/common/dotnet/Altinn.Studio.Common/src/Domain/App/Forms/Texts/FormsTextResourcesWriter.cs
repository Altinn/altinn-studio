using System;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// Writes the text resources of a text resource file into an <see cref="AppFileEdit"/>. Everything it does not change
/// stays as written.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class FormsTextResourcesWriter
{
    private readonly AppFileEdit _edit;

    /// <summary>A writer into the changes of one document.</summary>
    public FormsTextResourcesWriter(AppFileEdit edit)
    {
        SerializationCompat.ThrowIfNull(edit, nameof(edit));
        _edit = edit;
    }

    /// <summary>Gives a text resource the id it is looked up by.</summary>
    /// <exception cref="InvalidOperationException">The id is written more than once.</exception>
    public void SetId(TextResourceEntry resource, string id)
    {
        SerializationCompat.ThrowIfNull(id, nameof(id));
        Own(resource);
        const string name = FormsTextResourcesParser.IdName;
        switch (AppFileJson.Find(resource.Node, name, out NanoJsonProperty written))
        {
            case 0:
                _edit.Json.Add(resource.Node, name, NanoJsonEdit.Quote(id));
                break;
            case 1:
                _edit.Json.Replace(written.Value, NanoJsonEdit.Quote(id));
                break;
            default:
                throw new InvalidOperationException($"'{name}' is written more than once.");
        }
    }

    /// <summary>Removes a text resource from the file.</summary>
    public void Remove(TextResourceEntry resource)
    {
        Own(resource);
        _edit.Json.RemoveItem(resource.List, resource.Node);
    }

    private void Own(TextResourceEntry resource)
    {
        SerializationCompat.ThrowIfNull(resource, nameof(resource));
        if (!ReferenceEquals(resource.Document, _edit.Document))
        {
            throw new ArgumentException("The text resource is not from the document being changed.", nameof(resource));
        }
    }
}
