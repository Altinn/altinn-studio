using System;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// An object section of an <see cref="AppSettingsDocument"/>, such as <c>MaskinportenSettings</c> or
/// <c>Integrations:Fiks:Maskinporten</c>. Only <see cref="AppSettingsParser"/> creates one.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record AppSettingsSection
{
    internal AppSettingsSection(
        AppSettingsDocument document,
        NanoJsonValue node,
        string path,
        TextRange range,
        ValueList<string> keys
    )
    {
        Document = document;
        Node = node;
        Path = path;
        Range = range;
        Keys = keys;
    }

    /// <summary>
    /// The configuration path of the section as written in the file, with <c>:</c> between levels.
    /// </summary>
    public string Path { get; }

    /// <summary>Where the section object is written in the file.</summary>
    public TextRange Range { get; }

    /// <summary>The direct property names written in this section, in the order they appear.</summary>
    public ValueList<string> Keys { get; }

    /// <summary>Whether this section has a direct property with <paramref name="name"/>, ignoring case.</summary>
    public bool HasKey(string name)
    {
        SerializationCompat.ThrowIfNull(name, nameof(name));
        for (int i = 0; i < Keys.Count; i++)
        {
            if (string.Equals(Keys[i], name, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    internal AppSettingsDocument Document { get; }

    internal NanoJsonValue Node { get; }
}
