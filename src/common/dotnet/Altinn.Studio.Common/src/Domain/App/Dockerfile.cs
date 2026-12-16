using System.Collections.Generic;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>What a <see cref="DockerfileDocument"/> says: its base images, in the order they are written.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class Dockerfile
{
    private Dockerfile(DockerfileDocument document)
    {
        var images = new List<DockerfileBaseImage>(document.BaseImages.Count);
        foreach (DockerfileBaseImageEntry entry in document.BaseImages)
        {
            images.Add(new DockerfileBaseImage(entry, entry.Repository, entry.Tag));
        }

        BaseImages = [.. images];
    }

    /// <summary>The base images declared by <c>FROM</c> instructions, in order.</summary>
    public ValueList<DockerfileBaseImage> BaseImages { get; }

    /// <summary>What a document says.</summary>
    public static Dockerfile Read(DockerfileDocument document)
    {
        SerializationCompat.ThrowIfNull(document, nameof(document));
        return new Dockerfile(document);
    }
}

/// <summary>
/// A base image read from a <c>FROM</c> instruction in a <see cref="DockerfileDocument"/>. Only
/// <see cref="Dockerfile"/> creates one.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record DockerfileBaseImage
{
    internal DockerfileBaseImage(DockerfileBaseImageEntry entry, string repository, string? tag)
    {
        Entry = entry;
        Repository = repository;
        Tag = tag;
    }

    /// <summary>The place in the document this base image was read from.</summary>
    public DockerfileBaseImageEntry Entry { get; }

    /// <summary>The image repository, such as <c>mcr.microsoft.com/dotnet/sdk</c>.</summary>
    public string Repository { get; }

    /// <summary>
    /// The image tag (including any trailing <c>@sha256:...</c> digest), or <c>null</c> when the instruction has no tag.
    /// </summary>
    public string? Tag { get; }
}
