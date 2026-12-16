using System.Diagnostics.CodeAnalysis;
using NuGet.Versioning;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>
/// Reads package versions written in a project file as NuGet reads them. A plain version and a bracketed single
/// version (<c>[1.0.0]</c>) name one version; ranges and floating versions do not.
/// </summary>
internal static class PackageVersions
{
    /// <summary>
    /// Parses a single version, either plain (<c>1.2.3</c>) or an exact bracketed pin (<c>[1.2.3]</c>).
    /// </summary>
    public static bool TryParseExact(string? text, [NotNullWhen(true)] out NuGetVersion? version, out bool bracketed)
    {
        var trimmed = text?.Trim() ?? "";
        if (trimmed.Length == 0)
        {
            version = null;
            bracketed = false;
            return false;
        }

        if (NuGetVersion.TryParse(trimmed, out var direct))
        {
            version = direct;
            bracketed = false;
            return true;
        }

        if (
            VersionRange.TryParse(trimmed, out var range)
            && !range.IsFloating
            && range.HasLowerAndUpperBounds
            && range.IsMinInclusive
            && range.IsMaxInclusive
            && range.MinVersion is { } min
            && min == range.MaxVersion
        )
        {
            version = min;
            bracketed = true;
            return true;
        }

        version = null;
        bracketed = false;
        return false;
    }

    /// <summary>Whether the text is a NuGet version range or floating version rather than a single version.</summary>
    public static bool IsRangeOrFloating(string? text)
    {
        var trimmed = text?.Trim() ?? "";
        return trimmed.Length > 0 && VersionRange.TryParse(trimmed, out _) && !TryParseExact(trimmed, out _, out _);
    }
}
