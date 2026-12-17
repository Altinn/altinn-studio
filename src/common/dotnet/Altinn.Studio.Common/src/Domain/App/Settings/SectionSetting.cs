using System;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// A setting of a group of settings that the app's code binds from a section it names, such as the settings of Fiks
/// Arkiv. Its key is known once the section is: <c>In(section)</c> gives the setting in that section.
/// </summary>
/// <typeparam name="T">What the setting is read as.</typeparam>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class SectionSetting<T>
{
    private readonly Func<string, AppSetting<T>> _declare;

    internal SectionSetting(string key, Func<string, AppSetting<T>> declare)
    {
        Key = key;
        _declare = declare;
    }

    /// <summary>The key in the section, such as <c>SuccessHandling:MarkInstanceComplete</c>.</summary>
    public string Key { get; }

    /// <summary>
    /// The setting in a section, by the path the code names it with. A path with <c>:</c> in it is a section in a
    /// section.
    /// </summary>
    public AppSetting<T> In(string section)
    {
        SerializationCompat.ThrowIfNull(section, nameof(section));
        return _declare(section + ":" + Key);
    }
}

/// <summary>Declares settings of a section that the app's code names.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
static class SectionSetting
{
    /// <summary>A setting that is on or off.</summary>
    public static SectionSetting<bool> Flag(string key) => new(key, AppSetting.Flag);

    /// <summary>A setting that is a text.</summary>
    public static SectionSetting<string> Text(string key) => new(key, AppSetting.Text);
}
