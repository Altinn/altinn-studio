using System;
using System.Globalization;
using System.Text.RegularExpressions;
using Altinn.Studio.Designer.Helpers;
using Altinn.Studio.Designer.Models;

namespace Altinn.Studio.Designer.Services.Implementation;

/// <summary>
/// A local repository folder renamed out of the way: by <c>RepositoryService</c> and
/// <c>GitRepoGitOpsConfigurationManager</c>, which rename a clone before deleting it in the background, and by code
/// removed in #10313, which kept the replaced clone as a backup. The name ends in the time of the rename.
/// </summary>
internal sealed record RepositoryCleanupLeftover(
    RepositoryCleanupLeftoverKind Kind,
    DateTimeOffset RenamedAt,
    string DeveloperPath,
    string OrganizationPath,
    string RepositoryPath
);

internal enum RepositoryCleanupLeftoverKind
{
    /// <summary>The name ends in <c>_SCHEDULED_FOR_DELETE_{time}</c>. The background deletion failed or never ended.</summary>
    ScheduledForDelete,

    /// <summary>The name ends in <c>_REPLACED_BY_NEW_CLONE_{time}</c>, a backup no code makes any more.</summary>
    ReplacedByNewClone,
}

internal static partial class RepositoryCleanupLeftoverName
{
    private const string UtcTimestampFormat = "yyyyMMddHHmmss";

    // Ticks have 18 digits for every date from the year 318 to 3168, and integer formatting never pads them with
    // zeros, so the first digit is not 0.
    private const int TicksLength = 18;

    // DateTime.Now.Ticks is local time in an unknown zone. UTC is at most 12 hours later than local time, in the
    // westernmost zone, so reading the ticks as that never makes a folder look older than it is.
    private static readonly TimeSpan s_latestUtcOffsetFromLocalTime = TimeSpan.FromHours(12);

    [GeneratedRegex(
        "^(?<repo>.+)_(?<kind>SCHEDULED_FOR_DELETE|REPLACED_BY_NEW_CLONE)_(?<time>[0-9]{14}|[1-9][0-9]{17})\\z",
        RegexOptions.CultureInvariant
    )]
    private static partial Regex LeftoverName();

    /// <summary>
    /// Reads a leftover's folder name as Designer wrote it: a valid repository name, the suffix, and the time of the
    /// rename. <c>RepositoryService</c> and the removed backup code wrote <c>DateTime.Now.Ticks</c>, and
    /// <c>GitRepoGitOpsConfigurationManager</c> the UTC time as <c>yyyyMMddHHmmss</c>.
    /// </summary>
    public static bool TryParse(
        string directoryName,
        out RepositoryCleanupLeftoverKind kind,
        out string originalRepository,
        out DateTimeOffset renamedAt
    )
    {
        kind = default;
        originalRepository = string.Empty;
        renamedAt = default;
        Match match = LeftoverName().Match(directoryName);
        if (!match.Success || !Guard.IsValidAppRepoName(match.Groups["repo"].Value))
        {
            return false;
        }

        string time = match.Groups["time"].Value;
        kind =
            match.Groups["kind"].Value == "SCHEDULED_FOR_DELETE"
                ? RepositoryCleanupLeftoverKind.ScheduledForDelete
                : RepositoryCleanupLeftoverKind.ReplacedByNewClone;
        bool parsed = time.Length switch
        {
            TicksLength => TryParseLocalTicks(time, out renamedAt),
            _ => kind == RepositoryCleanupLeftoverKind.ScheduledForDelete && TryParseUtcTimestamp(time, out renamedAt),
        };
        if (!parsed)
        {
            return false;
        }

        originalRepository = match.Groups["repo"].Value;
        return true;
    }

    /// <summary>
    /// Whether a folder is a leftover of a valid clone: its name as <see cref="TryParse"/> reads it, under
    /// developer and organization folders with valid names.
    /// </summary>
    public static bool TryParseInFolders(
        string developer,
        string organization,
        string directoryName,
        out RepositoryCleanupLeftoverKind kind,
        out DateTimeOffset renamedAt
    ) =>
        TryParse(directoryName, out kind, out string originalRepository, out renamedAt)
        && AltinnRepoEditingContext.TryFromOrgRepoDeveloper(organization, originalRepository, developer, out _);

    private static bool TryParseLocalTicks(string time, out DateTimeOffset renamedAt)
    {
        // 18 digits are always fewer ticks than DateTime.MaxValue's 19, with room for the offset.
        long ticks = long.Parse(time, NumberStyles.None, CultureInfo.InvariantCulture);
        renamedAt = new DateTimeOffset(ticks, TimeSpan.Zero) + s_latestUtcOffsetFromLocalTime;
        return true;
    }

    private static bool TryParseUtcTimestamp(string time, out DateTimeOffset renamedAt) =>
        DateTimeOffset.TryParseExact(
            time,
            UtcTimestampFormat,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out renamedAt
        );
}
