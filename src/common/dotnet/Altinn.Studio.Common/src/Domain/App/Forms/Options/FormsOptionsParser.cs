using System;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// Parses a list of options (<c>App/options/*.json</c>) as the app library reads it.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
static class FormsOptionsParser
{
    private const string ValueName = "value";

    /// <summary>
    /// Reads the options from UTF-8 JSON bytes. Returns <c>false</c> when the bytes are not UTF-8, not valid JSON,
    /// not a JSON array, or contain an entry that is not a JSON object.
    /// </summary>
    public static bool TryParse(ReadOnlySpan<byte> utf8, out ValueList<FormsOption> options)
    {
        options = [];
        if (!TextContent.TryDecode(utf8, out TextContent? text))
        {
            return false;
        }

        using NanoJsonReader reader = AppFileJson.CreateReader();
        if (!reader.TryRead(text.Value, out NanoJsonValue root, out _) || root.Type != NanoJsonType.Array)
        {
            return false;
        }

        var read = new FormsOption[root.Count];
        int index = 0;
        foreach (NanoJsonValue item in root.EnumerateArray())
        {
            if (item.Type != NanoJsonType.Object)
            {
                return false;
            }

            read[index++] = Read(item, exactCase: false);
        }

        options = new ValueList<FormsOption>(read);
        return true;
    }

    internal static FormsOption Read(NanoJsonValue item, bool exactCase)
    {
        int count = AppFileJson.Find(item, ValueName, out var value, exactCase);
        return new FormsOption(count == 1 && value.Value.TryGetString(out var text) ? text : null);
    }
}

/// <summary>An option listed in a file or on a component.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record FormsOption
{
    internal FormsOption(string? value) => Value = value;

    /// <summary>
    /// The value a choice of the option writes into the data model, when it is written once as a text. <c>null</c>
    /// when it is written otherwise, such as a number, <c>true</c> or <c>false</c>, or not at all.
    /// </summary>
    public string? Value { get; }
}
