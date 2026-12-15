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
                var shared = Shared(defined[before], later);
                if (required || shared is not null)
                    found.Add(new Wait(before, required, shared));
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

    // Files that one of the two edits and the other reads or edits.
    private static FilePattern? Shared(MigrationDefinition earlier, MigrationDefinition later)
    {
        foreach (var edited in earlier.Edits)
        {
            if (later.Reads.Concat(later.Edits).Any(used => used.Pattern.Overlaps(edited.Pattern)))
                return edited.Pattern;
        }
        foreach (var edited in later.Edits)
        {
            if (earlier.Reads.Any(read => read.Pattern.Overlaps(edited.Pattern)))
                return edited.Pattern;
        }
        return null;
    }
}

/// <summary>
/// An earlier migration that a migration waits for: because it requires it, because they share files that one of
/// them edits, or both.
/// </summary>
internal sealed record Wait(int Migration, bool Required, FilePattern? SharedFiles);
