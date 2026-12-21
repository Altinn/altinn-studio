using System;
using System.Globalization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// The versions of a package that a reference's version can give, read as NuGet reads it: an exact version, a range
/// in brackets or a floating version. The versions it asks for are taken to exist, as they do for the Altinn.App
/// packages an app references. When one does not, NuGet takes another, which only the build can tell.
/// </summary>
/// <remarks>
/// As in NuGet, a version has one to four numbers, which may have leading zeros, and a fourth number must be 0 here,
/// since a semantic version has three. A version that is not in brackets is the version, although NuGet reads it as
/// the lowest it accepts. A floating version can give versions up to the next one it does not match: <c>8.*</c>
/// those before <c>9.0.0-0</c>, and <c>9.0.0-preview.*</c> those up to <c>9.0.0</c>, which NuGet takes when it
/// exists. A range with a floating bound is not read.
/// </remarks>
internal sealed record PackageVersionRange
{
    private PackageVersionRange(
        SemanticVersion? lowest,
        bool lowestIncluded,
        SemanticVersion? highest,
        bool highestIncluded
    )
    {
        Lowest = lowest;
        LowestIncluded = lowestIncluded;
        Highest = highest;
        HighestIncluded = highestIncluded;
    }

    /// <summary>Which side of a version all the versions of a range are on.</summary>
    public enum Side
    {
        /// <summary>All of them come before it.</summary>
        Below,

        /// <summary>All of them are it or come after it.</summary>
        AtOrAbove,

        /// <summary>Some may be on either side.</summary>
        Either,
    }

    /// <summary>The lowest version, or <c>null</c> when there is none, as in <c>(,9.0.0)</c>.</summary>
    public SemanticVersion? Lowest { get; }

    /// <summary>Whether <see cref="Lowest"/> is one of the versions.</summary>
    public bool LowestIncluded { get; }

    /// <summary>The highest version, or <c>null</c> when there is none, as in <c>[8.0.0,)</c>.</summary>
    public SemanticVersion? Highest { get; }

    /// <summary>Whether <see cref="Highest"/> is one of the versions.</summary>
    public bool HighestIncluded { get; }

    /// <summary>The one version of the range, as NuGet writes it, or <c>null</c> when it has more.</summary>
    public SemanticVersion? Exact =>
        Lowest is not null && LowestIncluded && HighestIncluded && Lowest.CompareTo(Highest) == 0 ? Lowest : null;

    // Floating ranges like 8.* use 9.0.0-0 as the conventional v9 lower bound; an exclusive 9.0.0 still admits v9 pre-releases.
    public int? SingleMajor =>
        Lowest is { } low && Highest is { } high && (low.Major == high.Major || IsNextMajorBoundary("0"))
            ? low.Major
            : null;

    // A conventional stable range like [8,9) targets v8 even though it cannot prove the major that will restore.
    public int? TargetMajor => SingleMajor ?? (IsNextMajorBoundary(string.Empty) ? Lowest?.Major : null);

    private bool IsNextMajorBoundary(string preRelease) =>
        !HighestIncluded
        && Highest is { Minor: 0, Patch: 0 } high
        && high.Major - 1 == Lowest?.Major
        && high.PreRelease == preRelease;

    /// <summary>Whether the two give the same versions, however they are written, as <c>9.0</c> and <c>[9.0.0]</c> do.</summary>
    public bool IsSameAs(PackageVersionRange other) =>
        Same(Lowest, other.Lowest)
        && Same(Highest, other.Highest)
        && (Lowest is null || LowestIncluded == other.LowestIncluded)
        && (Highest is null || HighestIncluded == other.HighestIncluded);

    /// <summary>Reads a version as NuGet does, or returns <c>null</c> when it is not one this reads.</summary>
    public static PackageVersionRange? Read(string? text)
    {
        string trimmed = text?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
        {
            return null;
        }

        if (trimmed[0] is '[' or '(')
        {
            return Range(trimmed);
        }

        if (trimmed.AsSpan().IndexOf('*') >= 0)
        {
            return Floating(trimmed);
        }

        return Version(trimmed) is { } version ? new PackageVersionRange(version, true, version, true) : null;
    }

    /// <summary>Which side of <paramref name="version"/> all the versions are on.</summary>
    public Side RelativeTo(SemanticVersion version)
    {
        if (Highest is not null && (HighestIncluded ? Highest < version : Highest <= version))
        {
            return Side.Below;
        }

        return Lowest is not null && Lowest >= version ? Side.AtOrAbove : Side.Either;
    }

    /// <summary>Whether any of the versions is at or after <paramref name="from"/> and before <paramref name="before"/>.</summary>
    public bool Holds(SemanticVersion from, SemanticVersion before) =>
        (Highest is null || (HighestIncluded ? Highest >= from : Highest > from))
        && (Lowest is null || Lowest < before);

    // [1.0.0], [1.0.0,2.0.0), (,2.0.0], [1.0.0,) and the like.
    private static PackageVersionRange? Range(string text)
    {
        char close = text[text.Length - 1];
        if (text.Length < 3 || close is not (']' or ')'))
        {
            return null;
        }

        string inside = text.Substring(1, text.Length - 2);
        int comma = inside.AsSpan().IndexOf(',');
        if (comma < 0)
        {
            return text[0] == '[' && close == ']' && Version(inside.Trim()) is { } pinned
                ? new PackageVersionRange(pinned, true, pinned, true)
                : null;
        }

        string low = inside.Substring(0, comma).Trim();
        string high = inside.Substring(comma + 1).Trim();
        SemanticVersion? lowest = low.Length == 0 ? null : Version(low);
        SemanticVersion? highest = high.Length == 0 ? null : Version(high);
        bool lowestIncluded = text[0] == '[';
        bool highestIncluded = close == ']';
        bool valid =
            (low.Length == 0 || lowest is not null)
            && (high.Length == 0 || highest is not null)
            && (lowest is not null || highest is not null)
            && (
                lowest is null
                || highest is null
                || lowest < highest
                || (lowest.CompareTo(highest) == 0 && lowestIncluded && highestIncluded)
            );
        return valid ? new PackageVersionRange(lowest, lowestIncluded, highest, highestIncluded) : null;
    }

    // 8.*, 8.5.*, 8.5.0.*, *, 9.0.0-*, 9.0.0-preview.*, 8.*-* and *-*.
    private static PackageVersionRange? Floating(string text)
    {
        int dash = text.AsSpan().IndexOf('-');
        string numbers = dash < 0 ? text : text.Substring(0, dash);
        string? preRelease = dash < 0 ? null : text.Substring(dash + 1);
        if (text.AsSpan().IndexOf('+') >= 0 || (preRelease is not null && !IsFloatingPreRelease(preRelease)))
        {
            return null;
        }

        string[] parts = numbers.Split('.');
        if (parts[parts.Length - 1] == "*")
        {
            // The numbers float, and a pre-release floats with them, as in 8.*-* or 8.*-rc.*, or is absent.
            if (parts.Length > 4)
            {
                return null;
            }

            var fixedNumbers = new int[parts.Length - 1];
            for (int i = 0; i < fixedNumbers.Length; i++)
            {
                if (Number(parts[i]) is not { } number)
                {
                    return null;
                }

                fixedNumbers[i] = number;
            }

            string lowestPreRelease = preRelease is null ? string.Empty : "-" + LowestLabel(preRelease);
            SemanticVersion lowest = Semantic(Pad(fixedNumbers, 0), lowestPreRelease);
            if (fixedNumbers.Length == 0)
            {
                return new PackageVersionRange(lowest, true, null, false);
            }

            // The versions that start with the fixed numbers come before the first version of the next number. A
            // floating fourth number, as in 8.5.0.*, gives those before 8.5.1-0.
            // An int holds no next number after its largest, so such a version has no highest.
            int[] next = Pad(fixedNumbers, 0);
            if (next[fixedNumbers.Length - 1] == int.MaxValue)
            {
                return new PackageVersionRange(lowest, true, null, false);
            }

            next[fixedNumbers.Length - 1]++;
            return new PackageVersionRange(lowest, true, Semantic(next, "-0"), false);
        }

        // Only the pre-release floats, so the versions are pre-releases of one version, or that version.
        if (preRelease is null || Version(numbers) is not { } release || release.IsPreRelease)
        {
            return null;
        }

        return SemanticVersion.TryParse($"{release.Value}-{LowestLabel(preRelease)}", out SemanticVersion? lowestOfThem)
            ? new PackageVersionRange(lowestOfThem, true, release, true)
            : null;
    }

    // The lowest pre-release a floating one matches: 0 for *, rc.0 for rc.* and rc for rc*.
    private static string LowestLabel(string floatingPreRelease)
    {
        string prefix = floatingPreRelease.Substring(0, floatingPreRelease.Length - 1);
        return prefix.Length == 0 ? "0"
            : prefix[prefix.Length - 1] == '.' ? prefix + "0"
            : prefix;
    }

    // A pre-release that ends in *, with identifiers before it, as in *, rc*, rc.* and preview.1*.
    private static bool IsFloatingPreRelease(string preRelease)
    {
        if (preRelease.Length == 0 || preRelease[preRelease.Length - 1] != '*')
        {
            return false;
        }

        string before = preRelease.Substring(0, preRelease.Length - 1);
        if (before.Length > 0 && before[before.Length - 1] == '.')
        {
            before = before.Substring(0, before.Length - 1);
            if (before.Length == 0)
            {
                return false;
            }
        }

        return before.Length == 0 || SemanticVersion.TryParse("0.0.0-" + before, out _);
    }

    // One to four numbers, a pre-release and a build, as NuGet reads them, as the semantic version NuGet writes.
    private static SemanticVersion? Version(string text)
    {
        int plus = text.AsSpan().IndexOf('+');
        string build = plus < 0 ? string.Empty : text.Substring(plus);
        string beforeBuild = plus < 0 ? text : text.Substring(0, plus);
        int dash = beforeBuild.AsSpan().IndexOf('-');
        string preRelease = dash < 0 ? string.Empty : beforeBuild.Substring(dash);
        string[] parts = (dash < 0 ? beforeBuild : beforeBuild.Substring(0, dash)).Split('.');
        if (parts.Length > 4)
        {
            return null;
        }

        var numbers = new int[parts.Length];
        for (int i = 0; i < parts.Length; i++)
        {
            if (Number(parts[i]) is not { } number)
            {
                return null;
            }

            numbers[i] = number;
        }

        if (numbers.Length == 4 && numbers[3] != 0)
        {
            return null;
        }

        return SemanticVersion.TryParse(Text(Pad(numbers, 0)) + preRelease + build, out SemanticVersion? version)
            ? version
            : null;
    }

    // Digits that an int holds, with any number of leading zeros, as NuGet allows.
    private static int? Number(string text)
    {
        if (text.Length == 0)
        {
            return null;
        }

        foreach (char c in text)
        {
            if (!AsciiText.IsDigit(c))
            {
                return null;
            }
        }

        return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int number) ? number : null;
    }

    // The first three numbers, with the missing ones as the value given.
    private static int[] Pad(int[] numbers, int missing)
    {
        var three = new int[3];
        for (int i = 0; i < 3; i++)
        {
            three[i] = i < numbers.Length ? numbers[i] : missing;
        }

        return three;
    }

    private static bool Same(SemanticVersion? left, SemanticVersion? right) =>
        left is null ? right is null : right is not null && left.CompareTo(right) == 0;

    private static SemanticVersion Semantic(int[] numbers, string preRelease) =>
        SemanticVersion.Parse(Text(numbers) + preRelease);

    private static string Text(int[] numbers) =>
        string.Format(CultureInfo.InvariantCulture, "{0}.{1}.{2}", numbers[0], numbers[1], numbers[2]);
}
