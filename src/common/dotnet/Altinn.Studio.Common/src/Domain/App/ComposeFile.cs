using System;
using System.Collections.Generic;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// What a Docker Compose file at the root of an app's repository, such as <c>docker-compose.yml</c>, builds its
/// services with.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
static class ComposeFile
{
    /// <summary>The names of the Compose files at the root, as patterns: <c>compose*.yaml</c> and the like.</summary>
    public static readonly ValueList<string> RootPatterns =
    [
        "compose*.yaml",
        "compose*.yml",
        "docker-compose*.yaml",
        "docker-compose*.yml",
    ];

    private const int MaxDepth = 64;

    /// <summary>
    /// Whether a service of the file builds with the Dockerfile at <paramref name="dockerfile"/>, a path from the root
    /// such as <c>Dockerfile</c>. It is <c>null</c> when the file does not show it: it is not UTF-8 or YAML, or a
    /// service merges another (<c>&lt;&lt;</c>), extends one, or gives its build through an alias.
    /// </summary>
    /// <param name="utf8">The file.</param>
    /// <param name="dockerfile">The Dockerfile, as a path from the root.</param>
    public static bool? BuildsWith(ReadOnlySpan<byte> utf8, string dockerfile)
    {
        if (!TextContent.TryDecode(utf8, out TextContent? text))
        {
            return null;
        }

        using var reader = new NanoYamlReader(allowDuplicateKeys: true, maxDepth: MaxDepth);
        if (!reader.TryRead(text.Value, out NanoYamlValue root, out _))
        {
            return null;
        }

        if (root.Type is NanoYamlType.Undefined or NanoYamlType.Null)
        {
            return false;
        }

        if (root.Type != NanoYamlType.Mapping)
        {
            return null;
        }

        NanoYamlValue services = root.GetProperty("services");
        if (services.Type is NanoYamlType.Undefined or NanoYamlType.Null)
        {
            return false;
        }

        if (services.Type != NanoYamlType.Mapping)
        {
            return null;
        }

        string wanted = Normalize(dockerfile);
        bool? builds = false;
        foreach (NanoYamlProperty service in services.EnumerateObject())
        {
            bool? one = ServiceBuildsWith(service.Value, wanted);
            if (one == true)
            {
                return true;
            }

            if (one is null)
            {
                builds = null;
            }
        }

        return builds;
    }

    private static bool? ServiceBuildsWith(NanoYamlValue service, string wanted)
    {
        if (service.Type is NanoYamlType.Null)
        {
            return false;
        }

        if (service.Type != NanoYamlType.Mapping)
        {
            return null;
        }

        foreach (NanoYamlProperty field in service.EnumerateObject())
        {
            if (field.Key.StringEquals("<<") || field.Key.StringEquals("extends"))
            {
                return null;
            }
        }

        NanoYamlValue build = service.GetProperty("build");
        switch (build.Type)
        {
            case NanoYamlType.Undefined:
            case NanoYamlType.Null:
                return false;
            case NanoYamlType.String:
                return Path(build.GetString(), null) is { } path ? path == wanted : null;
            case NanoYamlType.Mapping:
                return MappingBuildsWith(build, wanted);
            default:
                return null;
        }
    }

    private static bool? MappingBuildsWith(NanoYamlValue build, string wanted)
    {
        NanoYamlValue context = build.GetProperty("context");
        NanoYamlValue dockerfile = build.GetProperty("dockerfile");
        if (build.GetProperty("dockerfile_inline").Type is not NanoYamlType.Undefined)
        {
            return false;
        }

        if (
            context.Type is not (NanoYamlType.Undefined or NanoYamlType.String)
            || dockerfile.Type is not (NanoYamlType.Undefined or NanoYamlType.String)
        )
        {
            return null;
        }

        string? path = Path(
            context.Type == NanoYamlType.String ? context.GetString() : ".",
            dockerfile.Type == NanoYamlType.String ? dockerfile.GetString() : null
        );
        return path is null ? null : path == wanted;
    }

    // The Dockerfile a build reads, as a path from the root: empty for a remote context, such as a Git URL, which
    // has none of the repository's, and null when a variable or an absolute path hides which file it is.
    private static string? Path(string context, string? dockerfile)
    {
        if (context.AsSpan().Contains("://".AsSpan(), StringComparison.Ordinal))
        {
            return string.Empty;
        }

        string file = dockerfile ?? "Dockerfile";
        if (
            context.AsSpan().IndexOf('$') >= 0
            || file.AsSpan().IndexOf('$') >= 0
            || (file.Length > 0 && file[0] == '/')
        )
        {
            return null;
        }

        return Normalize(context + "/" + file);
    }

    private static string Normalize(string path)
    {
        var parts = new List<string>();
        foreach (string part in path.Replace('\\', '/').Split('/'))
        {
            if (part.Length == 0 || part == ".")
            {
                continue;
            }

            if (part == ".." && parts.Count > 0 && parts[parts.Count - 1] != "..")
            {
                parts.RemoveAt(parts.Count - 1);
                continue;
            }

            parts.Add(part);
        }

        return string.Join("/", parts);
    }
}
