using System;
using System.Collections.Generic;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Designer.Services.Implementation.AppContract;

/// <summary>What the build records on a release's image.</summary>
/// <param name="RuntimeVersion">The runtime version, or <c>null</c> for a legacy app.</param>
/// <param name="AltinnAppVersion">The exact Altinn.App version the app references, if any.</param>
public sealed record AppRuntimeVersion(RuntimeVersion? RuntimeVersion, string? AltinnAppVersion);

/// <summary>The release's runtime version is not clear, so Studio does not build it.</summary>
public sealed class AppRuntimeVersionException(string message, IReadOnlyList<string> details) : Exception(message)
{
    /// <summary>What makes it unclear, such as the errors in <c>deployment/app.yaml</c>.</summary>
    public IReadOnlyList<string> Details { get; } = details;
}
