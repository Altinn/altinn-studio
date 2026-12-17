using Altinn.Studio.Common.AppTesting;

namespace Studioctl.Tests.Upgrade;

/// <summary>An app in a folder of its own, which is deleted with it.</summary>
internal sealed class AppFolder : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("studioctl-upgrade-test-");

    public AppFolder(TestApp app)
    {
        Root = PhysicalPath(_folder.FullName);
        foreach (var path in app.Paths)
            Write(path, app.ReadBytes(path));
    }

    public string Root { get; }

    // On macOS the temp folder is behind "/var", which links to "/private/var". Git resolves the link, so with the
    // unresolved path every path relative to the repository would point outside it.
    private static string PhysicalPath(string path)
    {
        var resolved = Path.GetPathRoot(path);
        if (string.IsNullOrEmpty(resolved))
            return path;
        foreach (var segment in Path.GetRelativePath(resolved, path).Split(Path.DirectorySeparatorChar))
        {
            resolved = Path.Combine(resolved, segment);
            if (Directory.ResolveLinkTarget(resolved, returnFinalTarget: true) is { } target)
                resolved = target.FullName;
        }
        return resolved;
    }

    public string PathOf(string path) => Path.Combine(Root, path.Replace('/', Path.DirectorySeparatorChar));

    public string Text(string path) => File.ReadAllText(PathOf(path));

    public void Write(string path, byte[] content)
    {
        var file = PathOf(path);
        Directory.CreateDirectory(Path.GetDirectoryName(file) ?? Root);
        File.WriteAllBytes(file, content);
    }

    public void Write(string path, string text) => Write(path, System.Text.Encoding.UTF8.GetBytes(text));

    public void Dispose()
    {
        foreach (var file in _folder.EnumerateFiles("*", SearchOption.AllDirectories))
            file.Attributes &= ~FileAttributes.ReadOnly;
        _folder.Delete(recursive: true);
    }
}
