using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// Writes the settings of a settings file into an <see cref="AppFileEdit"/>. Everything it does not change stays as
/// written.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class AppSettingsWriter
{
    private readonly AppFileEdit _edit;
    private readonly AppSettingsDocument _document;

    /// <summary>A writer into the changes of a document.</summary>
    public AppSettingsWriter(AppSettingsDocument document, AppFileEdit edit)
    {
        SerializationCompat.ThrowIfNull(document, nameof(document));
        SerializationCompat.ThrowIfNull(edit, nameof(edit));
        if (!ReferenceEquals(edit.Document, document))
        {
            throw new System.ArgumentException("The changes are not to that document.", nameof(edit));
        }

        _document = document;
        _edit = edit;
    }

    /// <summary>
    /// Removes a setting, whatever it is given. Returns whether the file gave it a value, which includes <c>null</c>.
    /// </summary>
    public bool Remove<T>(AppSetting<T> setting)
    {
        SerializationCompat.ThrowIfNull(setting, nameof(setting));
        if (!_document.TryFind(setting.Key, out AppSettingsDocument.Place place))
        {
            return false;
        }

        _edit.Json.Remove(place.Container, place.Property);
        return true;
    }
}
