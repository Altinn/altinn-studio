using System;
using System.Globalization;
using System.Text.RegularExpressions;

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
    private const string ScheduledForDelete = "SCHEDULED_FOR_DELETE";

    // RepositoryService writes DateTime.Now.Ticks, as the removed backup code did, and
    // GitRepoGitOpsConfigurationManager the UTC time as yyyyMMddHHmmss.
    private const string UtcTimestampFormat = "yyyyMMddHHmmss";

    [GeneratedRegex(
        "_(?<kind>SCHEDULED_FOR_DELETE|REPLACED_BY_NEW_CLONE)_(?<time>[0-9]+)$",
        RegexOptions.CultureInvariant
    )]
    private static partial Regex LeftoverSuffix();

    /// <summary>
    /// Whether the folder name has the suffix of a leftover, whether or not its time can be read.
    /// </summary>
    public static bool HasLeftoverSuffix(string directoryName) => LeftoverSuffix().IsMatch(directoryName);

    /// <summary>
    /// Reads the kind and the time of the rename from a leftover's folder name. Ticks of local time are read as UTC:
    /// the cleanup waits hours longer than any time zone offset before deleting.
    /// </summary>
    public static bool TryParse(
        string directoryName,
        out RepositoryCleanupLeftoverKind kind,
        out DateTimeOffset renamedAt
    )
    {
        kind = default;
        renamedAt = default;
        Match match = LeftoverSuffix().Match(directoryName);
        if (!match.Success)
        {
            return false;
        }

        if (!TryParseTime(match.Groups["time"].Value, out renamedAt))
        {
            return false;
        }

        kind =
            match.Groups["kind"].Value == ScheduledForDelete
                ? RepositoryCleanupLeftoverKind.ScheduledForDelete
                : RepositoryCleanupLeftoverKind.ReplacedByNewClone;
        return true;
    }

    private static bool TryParseTime(string time, out DateTimeOffset renamedAt)
    {
        // Ticks of any date after year 1 have more digits than the UTC format.
        if (time.Length == UtcTimestampFormat.Length)
        {
            return DateTimeOffset.TryParseExact(
                time,
                UtcTimestampFormat,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out renamedAt
            );
        }

        if (
            long.TryParse(time, NumberStyles.None, CultureInfo.InvariantCulture, out long ticks)
            && ticks <= DateTime.MaxValue.Ticks
        )
        {
            renamedAt = new DateTimeOffset(ticks, TimeSpan.Zero);
            return true;
        }

        renamedAt = default;
        return false;
    }
}
