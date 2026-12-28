using System;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// A target framework of .NET 5 or later without a platform, such as <c>net11.0</c>: a project that targets it runs on
/// that version of .NET. A moniker of .NET Framework, .NET Standard or a platform, such as <c>net48</c>,
/// <c>netstandard2.0</c> or <c>net11.0-windows</c>, is not one.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record DotnetTargetFramework
{
    private const string Prefix = "net";

    // .NET 5 is the first .NET whose monikers have the form net{major}.{minor}.
    private const int FirstMajor = 5;

    private DotnetTargetFramework(int major, int minor)
    {
        Major = major;
        Minor = minor;
    }

    /// <summary>The major of the .NET version, such as 11 for <c>net11.0</c>.</summary>
    public int Major { get; }

    /// <summary>The minor of the .NET version, such as 0 for <c>net11.0</c>.</summary>
    public int Minor { get; }

    /// <summary>The .NET version, such as <c>11.0</c>.</summary>
    public string Version => string.Format(CultureInfo.InvariantCulture, "{0}.{1}", Major, Minor);

    /// <summary>
    /// Reads a target framework moniker, without regard to case as MSBuild reads it: <c>net</c>, the major, a dot and
    /// the minor, each in decimal digits.
    /// </summary>
    public static bool TryParse(string? moniker, [NotNullWhen(true)] out DotnetTargetFramework? framework)
    {
        framework = null;
        if (moniker is null || !moniker.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string[] parts = moniker.Substring(Prefix.Length).Split('.');
        if (
            parts.Length == 2
            && int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int major)
            && major >= FirstMajor
            && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int minor)
        )
        {
            framework = new DotnetTargetFramework(major, minor);
        }

        return framework is not null;
    }

    /// <summary>The moniker, such as <c>net11.0</c>.</summary>
    public override string ToString() => Prefix + Version;
}
