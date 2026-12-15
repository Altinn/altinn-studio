using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2;

/// <summary>
/// One step of an upgrade: it reads what one version of the app library says, decides, and writes what the next
/// version reads. It declares the files it reads and edits, and reaches them only through what it declared.
/// </summary>
internal interface IMigration
{
    /// <summary>Names the migration in reports and to other migrations, such as <c>app.dataTypeTaskIds</c>.</summary>
    string Id { get; }

    /// <summary>What a person sees it as, such as <c>Data type taskIds</c>.</summary>
    string Name { get; }

    /// <summary>What a person sees when it had nothing to change or report.</summary>
    string CleanMessage => "No changes";

    /// <summary>Declares what the migration reads and edits, and what it runs. Called once.</summary>
    void Define(MigrationBuilder migration);
}

/// <summary>Where a migration declares its inputs. Each declaration gives the handle that reaches the input.</summary>
internal sealed class MigrationBuilder
{
    private readonly List<AppFile> _reads = [];
    private readonly List<AppFile> _sourceReads = [];
    private readonly List<AppFile> _edits = [];
    private readonly List<string> _requires = [];
    private Action<MigrationRun>? _run;

    private MigrationBuilder() { }

    /// <summary>Reads a file as the migrations before this one left it.</summary>
    public FileInput<T> Reads<T>(AppFile<T> file)
        where T : class, IAppDocument
    {
        _reads.Add(file);
        return new FileInput<T>(this, file, fromSource: false);
    }

    /// <summary>
    /// Reads a file as it was before the upgrade. It is for what the version being left said, which a later migration
    /// may remove, and it never makes this migration wait for another.
    /// </summary>
    public FileInput<T> ReadsSource<T>(AppFile<T> file)
        where T : class, IAppDocument
    {
        _sourceReads.Add(file);
        return new FileInput<T>(this, file, fromSource: true);
    }

    /// <summary>Reads a file as the migrations before this one left it, and changes it through writers.</summary>
    public FileEdit<T> Edits<T>(AppFile<T> file)
        where T : class, IAppDocument
    {
        _edits.Add(file);
        return new FileEdit<T>(this, file);
    }

    /// <summary>
    /// Names a migration that must have completed. When it has not, this one is blocked: it still runs, to say what
    /// it found, and its changes are not kept.
    /// </summary>
    public void Requires(string migrationId) => _requires.Add(migrationId);

    /// <summary>What the migration does with its inputs. Declared once.</summary>
    public void Runs(Action<MigrationRun> run)
    {
        if (_run is not null)
            throw new InvalidOperationException("A migration runs one thing.");
        _run = run;
    }

    internal static MigrationDefinition Define(IMigration migration)
    {
        var builder = new MigrationBuilder();
        migration.Define(builder);
        return new MigrationDefinition(
            builder,
            migration,
            [.. builder._reads],
            [.. builder._sourceReads],
            [.. builder._edits],
            [.. builder._requires],
            builder._run ?? throw new InvalidOperationException($"Migration '{migration.Id}' runs nothing.")
        );
    }
}

/// <summary>Reaches a file a migration declared to read.</summary>
internal sealed class FileInput<T>
    where T : class, IAppDocument
{
    internal FileInput(MigrationBuilder owner, AppFile<T> file, bool fromSource)
    {
        Owner = owner;
        File = file;
        FromSource = fromSource;
    }

    internal MigrationBuilder Owner { get; }
    internal AppFile<T> File { get; }
    internal bool FromSource { get; }
}

/// <summary>Reaches a file a migration declared to edit.</summary>
internal sealed class FileEdit<T>
    where T : class, IAppDocument
{
    internal FileEdit(MigrationBuilder owner, AppFile<T> file)
    {
        Owner = owner;
        File = file;
    }

    internal MigrationBuilder Owner { get; }
    internal AppFile<T> File { get; }
}

/// <summary>What a migration declared.</summary>
internal sealed record MigrationDefinition(
    MigrationBuilder Builder,
    IMigration Migration,
    ValueList<AppFile> Reads,
    ValueList<AppFile> SourceReads,
    ValueList<AppFile> Edits,
    ValueList<string> Requires,
    Action<MigrationRun> Run
)
{
    public string Id => Migration.Id;
    public string Name => Migration.Name;
}
