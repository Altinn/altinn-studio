using System;
using System.Collections.Generic;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// What a project file says it builds for, as MSBuild reads it: <c>TargetFramework</c> when it is set, so that the
/// project builds for that framework alone, or else <c>TargetFrameworks</c>, so that it builds once for each.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
abstract record ProjectTargetFramework
{
    private ProjectTargetFramework() { }

    internal static ProjectTargetFramework Read(string? targetFramework, string? targetFrameworks)
    {
        string single = targetFramework?.Trim() ?? string.Empty;
        if (single.Length > 0)
        {
            return DotnetTargetFramework.TryParse(single, out DotnetTargetFramework? dotnet)
                ? new Dotnet(dotnet)
                : new Other(single);
        }

        var several = new List<string>();
        foreach (string framework in (targetFrameworks ?? string.Empty).Split(';'))
        {
            if (framework.Trim().Length > 0)
            {
                several.Add(framework.Trim());
            }
        }

        return several.Count > 0 ? new Several([.. several]) : new NotSet();
    }

    /// <summary>
    /// The framework the project builds for, or the first of several, as written, or <c>null</c> when it sets none.
    /// </summary>
    public string? First =>
        this switch
        {
            Dotnet dotnet => dotnet.Framework.ToString(),
            Other other => other.Moniker,
            Several several => several.Monikers[0],
            _ => null,
        };

    /// <summary>The project sets neither, as far as the reader can read.</summary>
    public sealed record NotSet : ProjectTargetFramework;

    /// <summary><c>TargetFramework</c> is a version of .NET 5 or later without a platform.</summary>
    /// <param name="Framework">The framework.</param>
    public sealed record Dotnet(DotnetTargetFramework Framework) : ProjectTargetFramework;

    /// <summary>
    /// <c>TargetFramework</c> is another framework, such as <c>net48</c>, <c>netstandard2.0</c> or
    /// <c>net11.0-windows</c>, or a value the reader could not resolve.
    /// </summary>
    /// <param name="Moniker">The value, as the project gives it.</param>
    public sealed record Other(string Moniker) : ProjectTargetFramework;

    /// <summary>
    /// Only <c>TargetFrameworks</c> is set, so the project builds once for each of them, even when it names one, and
    /// publishing it takes <c>-f</c>.
    /// </summary>
    /// <param name="Monikers">The frameworks, as the project gives them, in its order. There is at least one.</param>
    public sealed record Several(ValueList<string> Monikers) : ProjectTargetFramework;
}
