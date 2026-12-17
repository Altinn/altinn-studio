using System;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// A setting that told v8 of the app library where in the app a folder or a file is, and what v8 took when no file
/// gave it. v9 has none of them: it reads every file where an app is created with it.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class V8AppFileLocation
{
    internal V8AppFileLocation(string key, string defaultValue)
    {
        Setting = AppSetting.Text(key);
        Default = defaultValue;
    }

    /// <summary>The setting.</summary>
    public AppSetting<string> Setting { get; }

    /// <summary>What v8 took when no file gave the setting.</summary>
    public string Default { get; }

    /// <summary>
    /// Whether a value names the same folder or file as <see cref="Default"/>. v8 joined the names into a path, which
    /// takes a slash at either end of a name as no slash. Case counts, as it does where apps run.
    /// </summary>
    public bool IsDefault(string value)
    {
        SerializationCompat.ThrowIfNull(value, nameof(value));
        return string.Equals(value.Trim('/', '\\'), Default.Trim('/', '\\'), StringComparison.Ordinal);
    }
}
