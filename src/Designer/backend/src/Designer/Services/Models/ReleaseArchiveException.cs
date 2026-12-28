using System;

namespace Altinn.Studio.Designer.Services.Models;

/// <summary>
/// Gitea's archive of a release's commit is incomplete, ambiguous or late, so creating the release fails rather than
/// deciding from it.
/// </summary>
public sealed class ReleaseArchiveException : Exception
{
    public ReleaseArchiveException() { }

    public ReleaseArchiveException(string message)
        : base(message) { }

    public ReleaseArchiveException(string message, Exception innerException)
        : base(message, innerException) { }
}
