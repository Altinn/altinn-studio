using System;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// A setting that an app reads from its settings files: the configuration key it is read by, such as
/// <c>AppSettings:EnforceDataTypeTaskId</c>, and the type it is read as. The settings a version of the app library
/// reads are declared once, in a class for that version, such as <see cref="V8Settings"/>.
/// </summary>
/// <typeparam name="T">What the setting is read as.</typeparam>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
abstract class AppSetting<T>
{
    private protected AppSetting(string key)
    {
        Key = key;
    }

    /// <summary>The configuration key, with <c>:</c> between a section and what is in it. Keys ignore case.</summary>
    public string Key { get; }

    // Reads the text .NET configuration has for the key as the setting's type, the way the configuration binder does.
    internal abstract bool TryBind(string text, out T value);
}

/// <summary>Declares settings.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
static class AppSetting
{
    /// <summary>A setting that is on or off.</summary>
    public static AppSetting<bool> Flag(string key) => new FlagSetting(key);

    /// <summary>A setting that is a text.</summary>
    public static AppSetting<string> Text(string key) => new TextSetting(key);

    private sealed class FlagSetting : AppSetting<bool>
    {
        public FlagSetting(string key)
            : base(key) { }

        internal override bool TryBind(string text, out bool value) => bool.TryParse(text, out value);
    }

    private sealed class TextSetting : AppSetting<string>
    {
        public TextSetting(string key)
            : base(key) { }

        internal override bool TryBind(string text, out string value)
        {
            value = text;
            return true;
        }
    }
}

/// <summary>What a settings file gives a setting, and where. Only the parser creates one.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record AppSettingValue<T>
{
    internal AppSettingValue(T value, TextRange range)
    {
        Value = value;
        Range = range;
    }

    /// <summary>The value, as the app reads it.</summary>
    public T Value { get; }

    /// <summary>Where the setting is written.</summary>
    public TextRange Range { get; }
}
