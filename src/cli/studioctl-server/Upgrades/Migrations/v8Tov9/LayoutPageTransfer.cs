using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

/// <summary>Locations that change after a page has already been checked for manual work.</summary>
internal abstract record LayoutPageChanges(ValueList<LayoutPageTransfer> Transfers) : UpgradeDetail;

internal readonly record struct LayoutPageCopy(string Source, string Destination, bool AlreadyPresent);

/// <summary>
/// The repository paths of one page before and after applying a batch of copies. An interrupted
/// upgrade can leave identical destinations alongside the source. A retained source is still actionable.
/// </summary>
internal sealed record LayoutPageTransfer(string Source, ValueList<string> Before, ValueList<string> After)
{
    internal static bool IsPage(string relativeToFolder) =>
        relativeToFolder.Split('/') is [AppPaths.LayoutsFolderName, var name]
        && name.EndsWith(".json", StringComparison.OrdinalIgnoreCase);

    internal static ValueList<LayoutPageTransfer> From(IEnumerable<LayoutPageCopy> copies, Func<string, bool> retired)
    {
        var transfers = new List<LayoutPageTransfer>();
        foreach (
            var page in copies
                .GroupBy(copy => copy.Source, StringComparer.Ordinal)
                .OrderBy(group => group.Key, StringComparer.Ordinal)
        )
        {
            var source = page.Key;
            var before = new List<string> { source };
            var after = new List<string>();
            if (!retired(source))
                after.Add(source);
            foreach (var copy in page)
            {
                if (copy.AlreadyPresent)
                    before.Add(copy.Destination);
                after.Add(copy.Destination);
            }
            if (!before.SequenceEqual(after, StringComparer.Ordinal))
                transfers.Add(new LayoutPageTransfer(source, [.. before], [.. after]));
        }
        return [.. transfers];
    }
}
