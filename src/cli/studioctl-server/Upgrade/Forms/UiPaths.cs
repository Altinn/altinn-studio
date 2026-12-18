using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.Forms;

// Paths matched by UiFolderFiles have at least one folder below App/ui.
internal static class UiPaths
{
    public static (string Folder, string Relative) Split(AppPath path)
    {
        var rest = path.Value[(AppPaths.Ui.Length + 1)..];
        var slash = rest.IndexOf('/');
        return (rest[..slash], rest[(slash + 1)..]);
    }

    public static string Layout(string folder, string page) =>
        $"{AppPaths.Ui}/{folder}/{AppPaths.LayoutsFolderName}/{page}.json";

    public static ILookup<string, AppPath> Group(IEnumerable<RawSource> files) =>
        files.ToLookup(file => Split(file.Path).Folder, file => file.Path, StringComparer.Ordinal);
}
