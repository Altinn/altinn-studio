using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.Frontend3To4;

internal static class UiFolders
{
    public static AppPath[] Layouts(IGrouping<string, AppPath> folder) =>
        [
            .. folder.Where(path =>
                path.Value.StartsWith($"{AppPaths.Ui}/{folder.Key}/layouts/", StringComparison.Ordinal)
            ),
        ];

    public static Finding MissingLayouts(string folder, FormsLayoutSetsDocument mapping)
    {
        var parser = new V8LayoutSetsParser(mapping);
        var tasks = new List<string>();
        foreach (var entry in mapping.Sets)
        {
            if (parser.TryParse(entry, out var set, out _) && set.Id == folder)
                tasks.AddRange(set.Tasks);
        }

        var subject = tasks.Count switch
        {
            0 => "The layout set has",
            1 => $"{tasks[0]} has",
            _ => $"{string.Join(", ", tasks)} have",
        };
        return Finding.Warning("layouts.missingPages", $"{subject} no pages in {AppPaths.Ui}/{folder}.");
    }
}
