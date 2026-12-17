using System.Text.Json;
using NuGet.Versioning;

namespace Altinn.Studio.Cli.Upgrade;

/// <summary>
/// NuGet still writes the dependency graph when it rejects a downgrade. A minimum comes from what a resolved
/// package asks for, even when a direct reference made NuGet choose a lower version.
/// </summary>
internal sealed record RestoreResult(
    IReadOnlyDictionary<string, NuGetVersion> Minimums,
    string? Error,
    ResolvedPackages? Packages
)
{
    internal static RestoreResult Read(ReadOnlyMemory<byte> assets)
    {
        using var document = JsonDocument.Parse(assets);
        var root = document.RootElement;
        var minimums = new Dictionary<string, NuGetVersion>(StringComparer.OrdinalIgnoreCase);
        var errors = new List<string>();
        var requests = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        if (root.TryGetProperty("logs", out var logs))
        {
            foreach (var log in logs.EnumerateArray())
            {
                var code = log.GetProperty("code").GetString();
                if (code != "NU1605" && log.GetProperty("level").GetString() != "Error")
                    continue;

                var message = log.GetProperty("message").GetString();
                if (log.TryGetProperty("libraryId", out var library) && library.GetString() is { } id)
                {
                    errors.Add($"{code} ({id}): {message}");
                    requests.TryAdd(id, []);
                }
                else
                    errors.Add($"{code}: {message}");
            }
        }

        var direct = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var provided = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (root.TryGetProperty("project", out var project) && project.TryGetProperty("frameworks", out var frameworks))
        {
            foreach (var framework in frameworks.EnumerateObject())
            {
                if (framework.Value.TryGetProperty("dependencies", out var references))
                    direct.UnionWith(references.EnumerateObject().Select(reference => reference.Name));
                if (framework.Value.TryGetProperty("packagesToPrune", out var pruned))
                    provided.UnionWith(pruned.EnumerateObject().Select(package => package.Name));
            }
        }

        var folders = root.TryGetProperty("packageFolders", out var packageFolders)
            ? packageFolders.EnumerateObject().Select(folder => folder.Name).ToArray()
            : [];
        var compileAssemblies = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var compileAssets = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var graph = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        var packages = root.GetProperty("targets")
            .EnumerateObject()
            .SelectMany(target => target.Value.EnumerateObject());
        foreach (var package in packages)
        {
            HashSet<string>? children = null;
            if (package.Value.TryGetProperty("type", out var type) && type.GetString() == "package")
            {
                var name = package.Name.Split('/')[0];
                if (!graph.TryGetValue(name, out children))
                {
                    children = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    graph.Add(name, children);
                }
                if (package.Value.TryGetProperty("compile", out var compile))
                {
                    foreach (var asset in compile.EnumerateObject())
                        compileAssemblies.Add(Path.GetFileName(asset.Name));
                    foreach (var path in CompilePaths(root, folders, package.Name, compile))
                        compileAssets[path] = name;
                }
            }
            if (!package.Value.TryGetProperty("dependencies", out var dependencies))
                continue;
            foreach (var dependency in dependencies.EnumerateObject())
            {
                var id = dependency.Name;
                children?.Add(id);
                var required = dependency.Value.GetString();
                if (requests.TryGetValue(id, out var by))
                    by.Add($"{package.Name} requires {id} {required}.");

                if (
                    required is not null
                    && VersionRange.TryParse(required, out var range)
                    && range.IsMinInclusive
                    && range.MinVersion is { } min
                    && (!minimums.TryGetValue(id, out var previous) || min > previous)
                )
                    minimums[id] = min;
            }
        }

        foreach (var by in requests.Values)
            errors.AddRange(by.Distinct(StringComparer.Ordinal));
        return new RestoreResult(
            minimums,
            errors.Count == 0 ? null : string.Join(Environment.NewLine, errors),
            new ResolvedPackages(direct, graph, provided, compileAssets, compileAssemblies)
        );
    }

    // A reference from a targeting pack can have the same file name as one from a package.
    private static IEnumerable<string> CompilePaths(
        JsonElement root,
        string[] folders,
        string package,
        JsonElement compile
    )
    {
        if (
            !root.TryGetProperty("libraries", out var libraries)
            || !libraries.TryGetProperty(package, out var library)
            || !library.TryGetProperty("path", out var path)
            || path.GetString() is not { } directory
        )
            yield break;

        foreach (var asset in compile.EnumerateObject())
        {
            foreach (var folder in folders)
                yield return Path.Join(folder, directory, asset.Name).Replace('/', Path.DirectorySeparatorChar);
        }
    }
}

internal sealed record ResolvedPackages(
    IReadOnlySet<string> Direct,
    IReadOnlyDictionary<string, HashSet<string>> Dependencies,
    IReadOnlySet<string> ProvidedByFramework,
    IReadOnlyDictionary<string, string> CompileAssets,
    IReadOnlySet<string> CompileAssemblies
)
{
    public HashSet<string> ReachableFrom(IEnumerable<string> roots)
    {
        var packages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pending = new Stack<string>(roots);
        while (pending.TryPop(out var id))
        {
            if (packages.Add(id) && Dependencies.TryGetValue(id, out var children))
            {
                foreach (var child in children)
                    pending.Push(child);
            }
        }
        return packages;
    }
}
