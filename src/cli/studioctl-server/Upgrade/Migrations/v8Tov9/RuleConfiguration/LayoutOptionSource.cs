using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration;

/// <summary>How a component declares query parameters for its options.</summary>
internal enum LayoutQueryParameters
{
    /// <summary>No declaration or an explicit null.</summary>
    Absent,

    /// <summary>An empty object.</summary>
    Empty,

    /// <summary>One or more parameters, or a declaration whose contents are unknown.</summary>
    Supplied,
}

/// <summary>
/// A single identifiable option source. A component with a mapping, a dynamic source or
/// competing declarations has no such source. Query parameters can still affect the result.
/// </summary>
internal abstract record LayoutOptionSource
{
    private LayoutOptionSource() { }

    /// <summary>Options declared directly on the component.</summary>
    public sealed record Inline(LayoutOptionValues Options) : LayoutOptionSource;

    /// <summary>An options ID as written. It may have no corresponding local file.</summary>
    public sealed record ById(string Id) : LayoutOptionSource;

    internal static LayoutOptionSource? Read(NanoJsonValue component)
    {
        if (Present(component.GetProperty("source")) || Present(component.GetProperty("mapping")))
        {
            return null;
        }

        var options = component.GetProperty("options");
        var id = component.GetProperty("optionsId");
        if (Present(id))
        {
            return !Present(options) && id.TryGetString(out var text) ? new ById(text) : null;
        }

        return LayoutOptionValues.Read(options) is { } values ? new Inline(values) : null;
    }

    private static bool Present(NanoJsonValue value) => value.Type is not (NanoJsonType.Undefined or NanoJsonType.Null);
}

/// <summary>
/// The same array syntax occurs in a component and in an options file. Preserve order,
/// duplicates and malformed entries so a caller never mistakes a partial list for a complete one.
/// </summary>
internal sealed record LayoutOptionValues(int ItemCount, ValueList<string?> ObjectValues)
{
    /// <summary>Whether every entry in the array was a JSON object.</summary>
    internal bool IsComplete => ObjectValues.Count == ItemCount;

    /// <summary>
    /// Reads an array, returning null for any other shape. Each object contributes one value,
    /// null if its value is missing or non-string. Non-objects contribute only to the item count.
    /// </summary>
    public static LayoutOptionValues? Read(NanoJsonValue options)
    {
        if (options.Type != NanoJsonType.Array)
        {
            return null;
        }

        var values = new List<string?>(options.Count);
        foreach (var item in options.EnumerateArray())
        {
            if (item.Type == NanoJsonType.Object)
            {
                values.Add(item.GetProperty("value").TryGetString(out var value) ? value : null);
            }
        }
        return new LayoutOptionValues(options.Count, [.. values]);
    }
}
