using System;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// A setting that v9 takes from the runtime, and what v8 gave an app for it, from the app template or the libraries'
/// defaults. Any other value in an app's files is the app's own, and the app may have depended on it.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class V8RuntimeSetting
{
    internal V8RuntimeSetting(string key, string? v8Value)
    {
        Setting = AppSetting.Text(key);
        V8Value = v8Value;
    }

    /// <summary>The setting.</summary>
    public AppSetting<string> Setting { get; }

    /// <summary>What v8 gave an app for the setting, or <c>null</c> when it gave none.</summary>
    public string? V8Value { get; }

    /// <summary>Whether a value is what v8 gave an app. Case counts.</summary>
    public bool IsV8Value(string value)
    {
        SerializationCompat.ThrowIfNull(value, nameof(value));
        return string.Equals(value, V8Value, StringComparison.Ordinal);
    }
}
