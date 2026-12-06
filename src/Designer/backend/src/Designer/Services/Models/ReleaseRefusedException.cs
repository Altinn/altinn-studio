using System;
using System.Collections.Generic;

namespace Altinn.Studio.Designer.Services.Models;

/// <summary>Studio refuses the release, since the app's runtime version or its spec is not clear.</summary>
/// <param name="code">The error code, from <c>ReleaseErrorCodes</c>.</param>
/// <param name="message">What is wrong, and what the app developer can do.</param>
/// <param name="details">The problems in <c>deployment/app.yaml</c>, if any.</param>
public sealed class ReleaseRefusedException(string code, string message, IReadOnlyList<string> details)
    : Exception(message)
{
    /// <summary>The error code, from <c>ReleaseErrorCodes</c>.</summary>
    public string Code { get; } = code;

    /// <summary>The problems in <c>deployment/app.yaml</c>, each with where in the file it is.</summary>
    public IReadOnlyList<string> Details { get; } = details;
}
