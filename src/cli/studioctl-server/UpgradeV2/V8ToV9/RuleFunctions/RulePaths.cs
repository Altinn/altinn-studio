using System.Text.RegularExpressions;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9.RuleFunctions;

/// <summary>
/// The paths of fields that a rule gives its function. In a repeating group, a rule writes the row as a placeholder,
/// such as <c>{0}</c> or <c>[{0}]</c>, which the app frontend replaces with the row of the component. An expression
/// on a component is resolved in the row of the component, so it has none. A row written as a number, such as
/// <c>[2]</c>, is that row in every row, and stays.
/// </summary>
internal static partial class RulePaths
{
    public static string WithoutRowPlaceholders(string path) =>
        path.Replace("[{0}]", "", StringComparison.Ordinal)
            .Replace("[{1}]", "", StringComparison.Ordinal)
            .Replace("{0}", "", StringComparison.Ordinal)
            .Replace("{1}", "", StringComparison.Ordinal);

    /// <summary>The field of the data model without any row, as its class and the components that bind it name it.</summary>
    public static string Field(string path) => WithoutRowPlaceholders(Row().Replace(path, ""));

    /// <summary>Strips bracketed row indices such as <c>[0]</c> and <c>[{0}]</c>.</summary>
    public static string WithoutRowIndices(string path) => Row().Replace(path, "");

    [GeneratedRegex(@"\[(?:\d+|\{[01]\})\]", RegexOptions.CultureInvariant)]
    private static partial Regex Row();
}
