using System.Collections.Concurrent;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade;

/// <summary>
/// The working tree of the Git repository that holds an app's folder, when the app's folder is below its root. The
/// app's project can import or reference files there, such as the in-repo test apps' <c>Directory.Build.props</c> and
/// the projects of the Altinn.App libraries' source, which <see cref="AppDescriptionReader.NeedsOutside"/> asks for.
/// </summary>
internal sealed class EnclosingCheckout
{
    private readonly string _appRoot;
    private readonly string _root;
    private readonly ConcurrentDictionary<string, byte[]?> _read = new(StringComparer.Ordinal);

    private EnclosingCheckout(string appRoot, string root, int foldersAbove)
    {
        _appRoot = appRoot;
        _root = root;
        FoldersAbove = foldersAbove;
    }

    /// <summary>How many folders above the app's root the checkout's root is.</summary>
    public int FoldersAbove { get; }

    /// <summary>
    /// The checkout that holds an app's folder, or <c>null</c> when the folder is not below the root of one.
    /// </summary>
    /// <param name="appFolder">The app's folder.</param>
    /// <param name="root">
    /// The checkout's root when the caller knows it, such as the working directory of the repository Git found, or
    /// <c>null</c> to take the nearest folder above the app that has <c>.git</c>.
    /// </param>
    public static EnclosingCheckout? Find(string appFolder, string? root = null)
    {
        var appRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(appFolder));
        var checkoutRoot = root is null
            ? NearestRepository(appRoot)
            : Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        if (checkoutRoot is null)
            return null;

        var relative = Path.GetRelativePath(checkoutRoot, appRoot);
        if (relative == "." || relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative))
            return null;

        var foldersAbove = relative
            .Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries)
            .Length;
        return new EnclosingCheckout(appRoot, checkoutRoot, foldersAbove);
    }

    /// <summary>
    /// The content of a file outside the app's folder, or <c>null</c> when the checkout has no such file, or the path
    /// is a link or leads out of the checkout. A file is read once.
    /// </summary>
    public byte[]? Read(OutsidePath path) =>
        _read.GetOrAdd(path.Value, static (_, state) => state.self.ReadFile(state.path), (self: this, path));

    private byte[]? ReadFile(OutsidePath path)
    {
        var file = Path.GetFullPath(Path.Combine(_appRoot, path.Value));
        if (!file.StartsWith(_root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            return null;

        try
        {
            var info = new FileInfo(file);
            return info.Exists && info.LinkTarget is null ? File.ReadAllBytes(file) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string? NearestRepository(string appRoot)
    {
        // An app that is a repository of its own is the root of its checkout.
        for (string? dir = appRoot; dir is not null; dir = Path.GetDirectoryName(dir))
        {
            var git = Path.Combine(dir, ".git");
            if (Directory.Exists(git) || File.Exists(git))
                return Path.TrimEndingDirectorySeparator(dir);
        }

        return null;
    }
}
