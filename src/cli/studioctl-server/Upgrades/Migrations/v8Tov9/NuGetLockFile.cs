using System.Text.Json;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.StudioctlServer.Upgrades.Migrations.v8Tov9;

/// <summary>
/// NuGet can update a project's lock even when restore reports missing packages. Limit that
/// exception to the conventional file next to the project and the lifetime of one restore.
/// </summary>
internal sealed class NuGetLockFile
{
    private readonly string _root;
    private readonly string _relative;
    private readonly byte[]? _before;

    private NuGetLockFile(string root, string relative)
    {
        _root = root;
        _relative = relative;
        _before = Read(SafePath.Resolve(root, relative));
    }

    internal static NuGetLockFile Capture(string root, string projectFile)
    {
        var project = Path.GetFullPath(projectFile, root);
        var path = Path.Join(Path.GetDirectoryName(project), AppPaths.PackagesLockFileName);
        return new NuGetLockFile(root, Path.GetRelativePath(root, path).Replace(Path.DirectorySeparatorChar, '/'));
    }

    internal void Collect(CandidateWriter? edits)
    {
        var path = SafePath.Resolve(_root, _relative);
        var after = Read(path);
        if (
            after is null && _before is null
            || after is not null && _before is not null && after.AsSpan().SequenceEqual(_before)
        )
            return;
        if (after is null || !IsLockFile(after))
            throw new InvalidDataException($"Restore deleted or invalidated {_relative}.");

        // Roll back the SDK write in the private copy. Only the dependency repair may submit
        // this transition through the usual input, ownership and publication checks.
        DocumentEdit.ApplyAll([new DocumentEdit(path, after, _before)]);
        edits?.Apply([new DocumentEdit(path, _before, after)]);
    }

    private static byte[]? Read(string path) => File.Exists(path) ? File.ReadAllBytes(path) : null;

    private static bool IsLockFile(byte[] bytes)
    {
        try
        {
            using var document = JsonDocument.Parse(bytes);
            var root = document.RootElement;
            return root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("version", out var version)
                && version.ValueKind == JsonValueKind.Number
                && version.TryGetInt32(out var value)
                && value > 0
                && root.TryGetProperty("dependencies", out var dependencies)
                && dependencies.ValueKind == JsonValueKind.Object;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
