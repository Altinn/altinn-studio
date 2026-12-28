using Altinn.Studio.Common.Domain;

namespace Altinn.Studio.Cli.Upgrade;

/// <summary>
/// Which migrations of an upgrade wait for which. The upgrade lists its migrations in one order, and the result of the
/// upgrade is what running them one at a time in that order gives. A migration waits for an earlier one when either
/// reads or edits files the other edits, or when it requires it. Migrations that do not wait for each other can run
/// at the same time and give that same result.
/// </summary>
internal sealed class MigrationGraph
{
    private readonly ValueList<Wait>[] _waits;

    private MigrationGraph(ValueList<MigrationDefinition> migrations, ValueList<Wait>[] waits)
    {
        Migrations = migrations;
        _waits = waits;
    }

    /// <summary>The migrations, in the order the upgrade lists them.</summary>
    public ValueList<MigrationDefinition> Migrations { get; }

    /// <summary>The earlier migrations that the one at an index waits for.</summary>
    public ValueList<Wait> WaitsFor(int index) => _waits[index];

    public static MigrationGraph Build(IReadOnlyList<IMigration> migrations)
    {
        MigrationDefinition[] defined = [.. migrations.Select(MigrationBuilder.Define)];
        var indices = new Dictionary<string, int>(StringComparer.Ordinal);
        var waits = new ValueList<Wait>[defined.Length];
        for (var index = 0; index < defined.Length; index++)
        {
            var later = defined[index];
            var found = new List<Wait>();
            for (var before = 0; before < index; before++)
            {
                var requirement = RequirementOf(later, defined[before].Id);
                var left = LeftBy(defined[before], later);
                if (requirement != Requirement.None || left is not null || EditsWhatWasRead(defined[before], later))
                    found.Add(new Wait(before, requirement, left));
            }

            if (later.Requires.Concat(later.Follows).FirstOrDefault(id => !indices.ContainsKey(id)) is { } missing)
                throw new InvalidOperationException(
                    $"Migration '{later.Id}' requires '{missing}', which is not listed before it."
                );
            if (!indices.TryAdd(later.Id, index))
                throw new InvalidOperationException($"Two migrations are named '{later.Id}'.");
            waits[index] = [.. found];
        }
        return new MigrationGraph([.. defined], waits);
    }

    // Files the earlier one edits that the later one reads or edits.
    private static FilePattern? LeftBy(MigrationDefinition earlier, MigrationDefinition later) =>
        earlier
            .Edits.Where(edited => later.Reads.Concat(later.Edits).Any(used => used.Pattern.Overlaps(edited.Pattern)))
            .Select(edited => (FilePattern?)edited.Pattern)
            .FirstOrDefault();

    private static Requirement RequirementOf(MigrationDefinition later, string earlier)
    {
        if (later.Requires.Contains(earlier))
            return Requirement.Completed;
        return later.Follows.Contains(earlier) ? Requirement.Kept : Requirement.None;
    }

    // Whether the later one edits files the earlier one reads, which the earlier one must have read first.
    private static bool EditsWhatWasRead(MigrationDefinition earlier, MigrationDefinition later) =>
        later.Edits.Any(edited => earlier.Reads.Any(read => read.Pattern.Overlaps(edited.Pattern)));
}

/// <summary>
/// An earlier migration that a migration waits for.
/// </summary>
/// <param name="Migration">Where the earlier migration is in the upgrade's list.</param>
/// <param name="Requirement">What the migration needs of the earlier one.</param>
/// <param name="LeftFiles">
/// Files the earlier one edits that the migration reads or edits, so that it works on what the earlier one left.
/// <c>null</c> when there are none. How the earlier one ended makes a difference only to a migration that requires
/// it: one that works on what a required migration left does not run when that migration did not.
/// </param>
internal sealed record Wait(int Migration, Requirement Requirement, FilePattern? LeftFiles);

/// <summary>What a migration needs of an earlier one for its own changes to be kept.</summary>
internal enum Requirement
{
    /// <summary>Nothing: sharing files only sets the order.</summary>
    None,

    /// <summary>That the earlier one's changes were kept: it completed, or ended for a person to finish.</summary>
    Kept,

    /// <summary>That the earlier one completed.</summary>
    Completed,
}
