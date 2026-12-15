using Altinn.Studio.Common.Domain;

namespace Altinn.Studio.Cli.UpgradeV2;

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
                var required = later.Requires.Contains(defined[before].Id);
                var left = LeftBy(defined[before], later);
                if (required || left is not null || EditsWhatWasRead(defined[before], later))
                    found.Add(new Wait(before, required, left));
            }

            if (later.Requires.FirstOrDefault(id => !indices.ContainsKey(id)) is { } missing)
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

    // Whether the later one edits files the earlier one reads, which the earlier one must have read first.
    private static bool EditsWhatWasRead(MigrationDefinition earlier, MigrationDefinition later) =>
        later.Edits.Any(edited => earlier.Reads.Any(read => read.Pattern.Overlaps(edited.Pattern)));
}

/// <summary>
/// An earlier migration that a migration waits for.
/// </summary>
/// <param name="Migration">Where the earlier migration is in the upgrade's list.</param>
/// <param name="Required">Whether the migration requires the earlier one to have completed.</param>
/// <param name="LeftFiles">
/// Files the earlier one edits that the migration reads or edits, so that it works on what the earlier one left.
/// <c>null</c> when there are none. A migration that neither requires the earlier one nor works on what it left
/// waits only so that the earlier one has read the files before they are edited, and how the earlier one ended
/// makes no difference to it.
/// </param>
internal sealed record Wait(int Migration, bool Required, FilePattern? LeftFiles)
{
    /// <summary>Whether how the earlier migration ended decides what the migration can do.</summary>
    public bool DependsOnIt => Required || LeftFiles is not null;
}
