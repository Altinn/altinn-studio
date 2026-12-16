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

    public static Finding MissingLayouts(string folder) =>
        Finding.Warning("layouts.missingPages", $"No layouts folder found in {AppPaths.Ui}/{folder}.");
}
