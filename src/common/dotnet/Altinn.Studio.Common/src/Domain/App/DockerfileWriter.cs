using System;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// Writes changes to a <see cref="DockerfileDocument"/> into an <see cref="AppFileEdit"/>. Everything it does not
/// change stays as written.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class DockerfileWriter
{
    private readonly AppFileEdit _edit;
    private readonly DockerfileDocument _document;

    /// <summary>A writer into the changes of one document.</summary>
    public DockerfileWriter(AppFileEdit edit)
    {
        SerializationCompat.ThrowIfNull(edit, nameof(edit));
        _edit = edit;
        _document =
            edit.Document as DockerfileDocument
            ?? throw new ArgumentException("The changes are not to a Dockerfile.", nameof(edit));
    }

    /// <summary>
    /// Sets the tag of a <c>FROM</c> base image, leaving its repository, stage name, line endings and everything else
    /// in the file as written.
    /// </summary>
    public void SetTag(DockerfileBaseImageEntry baseImage, string tag)
    {
        SerializationCompat.ThrowIfNull(baseImage, nameof(baseImage));
        SerializationCompat.ThrowIfNull(tag, nameof(tag));
        if (!ReferenceEquals(baseImage.Document, _document))
        {
            throw new ArgumentException("The base image is not from the document being changed.", nameof(baseImage));
        }

        if (baseImage.Tag is null)
        {
            _edit.Text.Replace(baseImage.TagStart, baseImage.TagEnd, ":" + tag);
        }
        else
        {
            _edit.Text.Replace(baseImage.TagStart, baseImage.TagEnd, tag);
        }
    }
}
