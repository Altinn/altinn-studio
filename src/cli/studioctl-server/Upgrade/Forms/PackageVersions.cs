using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using Altinn.Studio.Common.Domain.App;
using NuGet.Versioning;

namespace Altinn.Studio.Cli.Upgrade.Forms;

/// <summary>
/// Reads package versions written in a project file as NuGet reads them, and picks the dependency group of a published
/// package that applies to a target framework. A plain version and a bracketed single version (<c>[1.0.0]</c>) name
/// one version; ranges and floating versions do not.
/// </summary>
internal static partial class PackageVersions
{
    public static bool TryReadEditable(
        ProjectReferenceItems.Item item,
        [NotNullWhen(true)] out NuGetVersion? version,
        out bool bracketed
    )
    {
        version = null;
        bracketed = false;
        return item.Operation == ProjectReferenceItems.Operation.Include
            && !item.Conditional
            && item.VersionOverride is null
            && TryParseExact(item.Version, out version, out bracketed);
    }

    private enum FrameworkKind
    {
        Other,
        Any,
        NetStandard,
        NetCore,
    }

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

    /// <summary>
    /// Groups direct <c>PackageReference</c> declarations other than the two packages of the app library by package ID,
    /// in declaration order, keeping only packages that at least one item includes.
    /// </summary>
    public static List<(string Id, List<ProjectReferenceItems.Item> Items)> GroupOtherPackages(
        IReadOnlyList<ProjectReferenceItems.Item> items
    )
    {
        var byId = new Dictionary<string, (string Id, List<ProjectReferenceItems.Item> Items)>(
            StringComparer.OrdinalIgnoreCase
        );
        var order = new List<string>();
        foreach (var item in items)
        {
            if (
                FormsAppLibrary.FindName(item.Name) is FormsAppLibrary.ApiPackageName or FormsAppLibrary.CorePackageName
                || item.Name.Contains('$', StringComparison.Ordinal)
                || item.Name.Contains(';', StringComparison.Ordinal)
            )
                continue;

            if (!byId.TryGetValue(item.Name, out var entry))
            {
                entry = (item.Name, []);
                byId.Add(item.Name, entry);
                order.Add(item.Name);
            }

            entry.Items.Add(item);
        }

        return
        [
            .. order
                .Select(name => byId[name])
                .Where(entry => entry.Items.Any(item => item.Operation == ProjectReferenceItems.Operation.Include)),
        ];
    }

    /// <summary>
    /// The dependency group NuGet selects for <paramref name="targetFramework"/>, or <c>null</c> when the package has
    /// no group compatible with it (including a package with no dependencies at all).
    /// </summary>
    public static PackageNeeds? SelectNeeds(PublishedVersion version, string targetFramework)
    {
        if (version.Needs.Count == 0)
            return null;

        var target = ParseFramework(targetFramework);
        if (target.Kind != FrameworkKind.NetCore)
            return null;

        PackageNeeds? best = null;
        (FrameworkKind Kind, Version Version, bool PlatformMatch) bestRank = (
            FrameworkKind.Other,
            new Version(0, 0),
            false
        );
        foreach (var group in version.Needs)
        {
            var candidate = ParseFramework(group.Framework);
            bool platformMatch;
            if (candidate.Kind == FrameworkKind.NetCore)
            {
                if (candidate.Version > target.Version)
                    continue;
                if (
                    candidate.Platform.Length > 0
                    && !string.Equals(candidate.Platform, target.Platform, StringComparison.OrdinalIgnoreCase)
                )
                    continue;
                platformMatch =
                    candidate.Platform.Length > 0
                    && string.Equals(candidate.Platform, target.Platform, StringComparison.OrdinalIgnoreCase);
            }
            else if (candidate.Kind is FrameworkKind.NetStandard or FrameworkKind.Any)
            {
                platformMatch = false;
            }
            else
            {
                continue;
            }

            var rank = (candidate.Kind, candidate.Version, platformMatch);
            if (best is null || IsBetter(rank, bestRank))
            {
                best = group;
                bestRank = rank;
            }
        }

        return best;
    }

    private static bool IsBetter(
        (FrameworkKind Kind, Version Version, bool PlatformMatch) candidate,
        (FrameworkKind Kind, Version Version, bool PlatformMatch) current
    )
    {
        if (candidate.Kind != current.Kind)
            return candidate.Kind > current.Kind;
        var compare = candidate.Version.CompareTo(current.Version);
        return compare != 0 ? compare > 0 : candidate.PlatformMatch && !current.PlatformMatch;
    }

    private static (FrameworkKind Kind, Version Version, string Platform) ParseFramework(string framework)
    {
        var trimmed = framework.Trim();
        if (trimmed.Length == 0 || string.Equals(trimmed, "any", StringComparison.OrdinalIgnoreCase))
            return (FrameworkKind.Any, new Version(0, 0), "");

        var net = NetCorePattern().Match(trimmed);
        if (net.Success)
            return (FrameworkKind.NetCore, Version.Parse(net.Groups["version"].Value), net.Groups["platform"].Value);

        var standard = NetStandardPattern().Match(trimmed);
        if (standard.Success)
            return (FrameworkKind.NetStandard, Version.Parse(standard.Groups["version"].Value), "");

        return (FrameworkKind.Other, new Version(0, 0), "");
    }

    [GeneratedRegex(
        @"^(?:net|netcoreapp|\.NETCoreApp)(?<version>\d+\.\d+)(?<platform>-[a-z][a-z0-9.]*)?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        matchTimeoutMilliseconds: 1000
    )]
    private static partial Regex NetCorePattern();

    [GeneratedRegex(
        @"^(?:netstandard|\.NETStandard)(?<version>\d+\.\d+)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        matchTimeoutMilliseconds: 1000
    )]
    private static partial Regex NetStandardPattern();
}
