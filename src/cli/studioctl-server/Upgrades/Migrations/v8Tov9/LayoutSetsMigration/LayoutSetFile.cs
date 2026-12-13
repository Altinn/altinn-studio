using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.LayoutSetsMigration;

/// <summary>
/// Observed v8 <c>App/ui/layout-sets.json</c> document carrying its parsed mapping and exact
/// source bytes so layout-set migration can delete it safely once every page has moved.
/// </summary>
internal sealed class LayoutSetFile
{
    private readonly byte[] _content;

    internal LayoutSetFile(byte[] content)
    {
        _content = content;
        if (!AppFileText.TryDecode(content, out var text, out _))
        {
            InvalidEncoding = true;
            return;
        }

        Document = V8LayoutSets.Parse(text, out var error);
        if (Document is null && error != default)
            Diagnostic = error.ToString();
    }

    internal static LayoutSetFile? Read(string root)
    {
        var file = Path.Combine(UpgradeApp.UiDirectory(root), AppPaths.LayoutSetsFileName);
        return File.Exists(file) ? new LayoutSetFile(File.ReadAllBytes(file)) : null;
    }

    internal V8LayoutSets? Document { get; }
    internal string? Diagnostic { get; }
    internal bool InvalidEncoding { get; }

    internal WorkspaceEdit.DeleteFile Delete() => WorkspaceEdit.Delete(AppPaths.LayoutSetsFileName, [.. _content]);
}
