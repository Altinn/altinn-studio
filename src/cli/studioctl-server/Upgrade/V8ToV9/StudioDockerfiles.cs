using System.Collections.Concurrent;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9;

/// <summary>
/// The Dockerfiles that studioctl is built with: Studio's default for each line of forms app base images, which the
/// build uses for an app without one, and the v8 template's.
/// </summary>
internal static class StudioDockerfiles
{
    private static readonly ConcurrentDictionary<string, Pair?> _defaults = new(StringComparer.Ordinal);
    private static readonly Lazy<Pair> _v8Template = new(() =>
        Read("template/v8")
        ?? throw new InvalidOperationException("studioctl-server is built without the v8 template's Dockerfile.")
    );

    /// <summary>A Dockerfile and the .dockerignore beside it.</summary>
    internal sealed record Pair(DockerfileDocument Dockerfile, DockerignoreDocument Dockerignore);

    /// <summary>The v8 app template's Dockerfile, on Microsoft's images.</summary>
    public static Pair V8Template => _v8Template.Value;

    /// <summary>Studio's default for a line, or null when studioctl is built without one for it.</summary>
    public static Pair? Default(BaseImageLine line) =>
        _defaults.GetOrAdd(line.Name, name => Read("base-images/" + name));

    private static Pair? Read(string folder)
    {
        if (
            Bytes(folder + "/" + AppPaths.Dockerfile) is not { } dockerfile
            || Bytes(folder + "/" + AppPaths.Dockerignore) is not { } dockerignore
        )
            return null;
        return
            DockerfileDocument.TryParse(dockerfile, out var document, out _)
            && DockerignoreDocument.TryParse(dockerignore, out var ignore, out _)
            ? new Pair(document, ignore)
            : null;
    }

    private static byte[]? Bytes(string name)
    {
        using var stream = typeof(StudioDockerfiles).Assembly.GetManifestResourceStream(name);
        if (stream is null)
            return null;
        using var bytes = new MemoryStream();
        stream.CopyTo(bytes);
        return bytes.ToArray();
    }
}
