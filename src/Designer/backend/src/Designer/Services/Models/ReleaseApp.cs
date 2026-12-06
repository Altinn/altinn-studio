using System;
using System.Collections.Generic;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Designer.Services.Models;

/// <summary>What a release records about the app, which the build writes as labels on its image.</summary>
/// <param name="RuntimeVersion">The runtime version, or <c>null</c> for a legacy app.</param>
/// <param name="FormsAppLibraryVersion">The exact version of the forms app library, for a forms app.</param>
/// <param name="AppSpec">The app's <see cref="AppSpecJson"/>, for a release with a runtime version.</param>
public sealed record ReleaseApp(RuntimeVersion? RuntimeVersion, string? FormsAppLibraryVersion, string? AppSpec);

/// <summary>Studio does not build the release, since the app's runtime version or its spec is not clear.</summary>
/// <param name="code">The error code, from <c>ReleaseErrorCodes</c>.</param>
/// <param name="message">What is wrong, and what the app developer can do.</param>
/// <param name="details">The problems in <c>deployment/app.yaml</c>, if any.</param>
public sealed class ReleaseAppException(string code, string message, IReadOnlyList<string> details) : Exception(message)
{
    /// <summary>The error code, from <c>ReleaseErrorCodes</c>.</summary>
    public string Code { get; } = code;

    /// <summary>The problems in <c>deployment/app.yaml</c>, each with where in the file it is.</summary>
    public IReadOnlyList<string> Details { get; } = details;
}
