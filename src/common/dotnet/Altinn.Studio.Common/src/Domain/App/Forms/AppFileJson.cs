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

    // How many properties of an object have a name, and the last of them, which is the one that is read. The app
    // library ignores case in a name. The app frontend, which reads the layout pages, does not.
    internal static int Find(NanoJsonValue container, string name, out NanoJsonProperty last, bool exactCase = false)
    {
        last = default;
        if (container.Type != NanoJsonType.Object)
        {
            return 0;
        }

        int count = 0;
        foreach (NanoJsonProperty property in container.EnumerateObject())
        {
            if (exactCase ? property.IsPropertyName(name.AsSpan()) : property.IsPropertyNameIgnoreCase(name.AsSpan()))
            {
                last = property;
                count++;
            }
        }

        return count;
    }

    // The string an object has under a name: null when it has none there, or has null. False when it is written more
    // than once or is not a string, with what is wrong and the value that it is wrong at.
    internal static bool TryReadString(
        NanoJsonValue container,
        string name,
        out string? text,
        out AppFileProblemKind wrong,
        out NanoJsonValue at,
        bool exactCase = false
    )
    {
        text = null;
        wrong = default;
        int count = Find(container, name, out NanoJsonProperty property, exactCase);
        at = property.Value;
        if (count > 1)
        {
            wrong = AppFileProblemKind.Repeated;
            return false;
        }

        if (count == 0 || property.Value.Type == NanoJsonType.Null)
        {
            return true;
        }

        if (property.Value.TryGetString(out text))
        {
            return true;
        }

        text = null;
        wrong = AppFileProblemKind.WrongType;
        return false;
    }

    // Whether two values say the same, however they are written: the same names with the same values, in any order.
    // An object with a name written twice says nothing for certain.
    internal static bool SameValue(NanoJsonValue left, NanoJsonValue right)
    {
        if (left.Type != right.Type)
        {
            return false;
        }

        switch (left.Type)
        {
            case NanoJsonType.Object:
                if (left.Count != right.Count)
                {
                    return false;
                }

                foreach (NanoJsonProperty property in left.EnumerateObject())
                {
                    if (
                        Find(left, property.Name, out _, exactCase: true) != 1
                        || Find(right, property.Name, out NanoJsonProperty other, exactCase: true) != 1
                        || !SameValue(property.Value, other.Value)
                    )
                    {
                        return false;
                    }
                }

                return true;
            case NanoJsonType.Array:
                if (left.Count != right.Count)
                {
                    return false;
                }

                NanoJsonArrayEnumerator items = right.EnumerateArray();
                foreach (NanoJsonValue item in left.EnumerateArray())
                {
                    if (!items.MoveNext() || !SameValue(item, items.Current))
                    {
                        return false;
                    }
                }

                return true;
            case NanoJsonType.String:
                return left.GetString() == right.GetString();
            case NanoJsonType.Number:
                return left.GetNumber().Equals(right.GetNumber());
            case NanoJsonType.Boolean:
                return left.GetBool() == right.GetBool();
            default:
                return true;
        }
    }
}
