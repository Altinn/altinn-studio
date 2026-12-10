using System;
using System.Collections.Generic;
using System.Linq;

namespace Altinn.Studio.Designer.Services.Models;

/// <summary>Studio refuses the release, since the app's runtime version or its spec is not clear.</summary>
/// <param name="code">The error code, from <c>ReleaseErrorCodes</c>.</param>
/// <param name="problems">Why, as the frontend words it.</param>
public sealed class ReleaseRefusedException(string code, IReadOnlyList<ReleaseProblem> problems)
    : Exception($"Studio refuses the release with {code}: {string.Join(", ", problems.Select(p => p.Kind))}.")
{
    /// <summary>The error code, from <c>ReleaseErrorCodes</c>.</summary>
    public string Code { get; } = code;

    /// <summary>Why, as the frontend words it.</summary>
    public IReadOnlyList<ReleaseProblem> Problems { get; } = problems;
}
