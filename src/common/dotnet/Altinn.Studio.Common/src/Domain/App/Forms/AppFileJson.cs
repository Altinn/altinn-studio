using System;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// The JSON grammar the app reads its configuration files with (<c>AppFileJson</c> in Altinn.App.Core), so that
/// the readers interpret a file as the app will. The app takes the last of two properties with the same name.
/// </summary>
internal static class AppFileJson
{
    // An edit can reject duplicate keys where accepting the last value would hide an ambiguity.
    internal static NanoJsonReader CreateReader(bool allowDuplicateKeys = true) =>
        new(allowTrailingCommas: true, allowComments: true, allowDuplicateKeys: allowDuplicateKeys);

    // A reader may use the runtime's effective value. An edit or a diagnostic also needs to know
    // whether another declaration (including a differently cased spelling) would be hidden.
    internal static (NanoJsonValue Value, bool IsRepeated) ReadProperty(NanoJsonValue parent, string name)
    {
        NanoJsonValue value = default;
        bool repeated = false;
        foreach (var property in parent.EnumerateObject())
        {
            if (property.IsPropertyNameIgnoreCase(name.AsSpan()))
            {
                repeated = value.Type != NanoJsonType.Undefined;
                value = property.Value;
            }
        }

        return (value, repeated);
    }

    // How many properties of an object have a name, ignoring case as the app does, and the last of them, which is
    // the one the app reads.
    internal static int Find(NanoJsonValue container, string name, out NanoJsonProperty last)
    {
        last = default;
        if (container.Type != NanoJsonType.Object)
        {
            return 0;
        }

        int count = 0;
        foreach (NanoJsonProperty property in container.EnumerateObject())
        {
            if (property.IsPropertyNameIgnoreCase(name.AsSpan()))
            {
                last = property;
                count++;
            }
        }

        return count;
    }
}
