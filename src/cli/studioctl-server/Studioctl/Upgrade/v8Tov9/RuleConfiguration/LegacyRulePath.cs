using System.Text.RegularExpressions;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration;

/// <summary>
/// A converted expression must retain explicit indices such as [2]. Looking up the control
/// that supplies its input instead compares the field across every row.
/// </summary>
internal static partial class LegacyRulePath
{
    internal static string WithoutPlaceholders(string path) =>
        RemoveBarePlaceholders(
            path.Replace("[{0}]", "", StringComparison.Ordinal).Replace("[{1}]", "", StringComparison.Ordinal)
        );

    internal static string ConditionalField(string path) => RemoveBarePlaceholders(WithoutRowIndices(path));

    private static string RemoveBarePlaceholders(string path) =>
        path.Replace("{0}", "", StringComparison.Ordinal).Replace("{1}", "", StringComparison.Ordinal);

    internal static string WithoutRowIndices(string path) => RowIndex().Replace(path, "");

    [GeneratedRegex(@"\[(?:\d+|\{[01]\})\]")]
    private static partial Regex RowIndex();
}
