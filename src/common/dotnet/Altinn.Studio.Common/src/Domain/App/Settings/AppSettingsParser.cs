using System;
using System.Diagnostics.CodeAnalysis;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// Parses the settings of an <see cref="AppSettingsDocument"/> as an app reads them, which is as .NET configuration
/// binds them: a value written as text, a number or <c>true</c> and <c>false</c> is a text that is then read as the
/// type of the setting. A setting either parses into a valid value or gives an <see cref="AppFileProblem"/>.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class AppSettingsParser
{
    private readonly AppSettingsDocument _document;

    /// <summary>A parser of the settings of a document.</summary>
    public AppSettingsParser(AppSettingsDocument document)
    {
        SerializationCompat.ThrowIfNull(document, nameof(document));
        _document = document;
    }

    /// <summary>
    /// Whether the file writes the setting, nested or flattened and ignoring case, whatever value it gives it
    /// (including <c>null</c>).
    /// </summary>
    public bool IsConfigured<T>(AppSetting<T> setting)
    {
        SerializationCompat.ThrowIfNull(setting, nameof(setting));
        return _document.TryFind(setting.Key, out _);
    }

    /// <summary>
    /// Parses one setting. The value is <c>null</c> when the file does not give the setting one, which includes giving
    /// it <c>null</c>. A value that cannot be read as the type of the setting is a problem.
    /// </summary>
    public bool TryParse<T>(
        AppSetting<T> setting,
        out AppSettingValue<T>? value,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        SerializationCompat.ThrowIfNull(setting, nameof(setting));
        value = null;
        problem = null;
        if (
            !_document.TryFind(setting.Key, out AppSettingsDocument.Place place)
            || place.Property.Value.Type == NanoJsonType.Null
        )
        {
            return true;
        }

        NanoJsonValue written = place.Property.Value;
        TextRange range = _document.Range(written);
        // Configuration has a text for every value: a number and true and false as they are written.
        string text = written.TryGetString(out string quoted)
            ? quoted
            : _document.Content.Value.Substring(written.Start, written.End - written.Start);
        if (setting.TryBind(text, out T bound))
        {
            value = new AppSettingValue<T>(bound, range);
            return true;
        }

        problem = new AppFileProblem(AppFileProblemKind.WrongType, setting.Key, range);
        return false;
    }
}
