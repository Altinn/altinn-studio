using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade;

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

/// <summary>
/// Where a migration declares its inputs. Each declaration gives the handle that reaches the input when the
/// migration runs.
/// <list type="bullet">
/// <item><c>Reads</c>: the files as the migrations before this one left them.</item>
/// <item>
/// <c>ReadsApp</c>: the app as the migrations before this one left it, as the domain model describes it. It reads the
/// files the description is read from.
/// </item>
/// <item>
/// <c>ReadsSource</c>: the files as they were before the upgrade. It is for what the version being left said, which a
/// later migration may remove, and it never makes this migration wait for another.
/// </item>
/// <item><c>Edits</c>: the files as the migrations before this one left them, to change through writers.</item>
/// <item><c>Needs</c>: a value the engine works out from the app, such as what a restore of its packages gives.</item>
/// </list>
/// </summary>
internal sealed class MigrationBuilder
{
    private readonly List<AppFileKind> _reads = [];
    private readonly List<AppFileKind> _sourceReads = [];
    private readonly List<AppFileKind> _edits = [];
    private readonly List<IDerived> _needs = [];
    private readonly List<string> _requires = [];
    private readonly List<string> _follows = [];
    private Action<MigrationRun>? _run;

    private MigrationBuilder() { }

    internal bool HasEdits => _edits.Count > 0;

    public FileInput<T> Reads<T>(AppFile<T> file)
        where T : class, IAppDocument => new(Declare(_reads, file), fromSource: false);

    public FileSetInput<T> Reads<T>(AppFileSet<T> files)
        where T : class, IAppDocument => new(Declare(_reads, files), fromSource: false);

    public CSharpInput Reads(CSharpFiles files) => new(Declare(_reads, Compiled(_reads, files)), fromSource: false);

    public RawInput Reads(RawFiles files) => new(Declare(_reads, files), fromSource: false);

    /// <summary>
    /// Declares that the migration reads the app's <see cref="AppDescription"/> as the migrations before this one left
    /// the app. It reads every file the description is read from, so it runs after each migration before it that edits
    /// one.
    /// </summary>
    public AppInput ReadsApp()
    {
        foreach (var files in AppInput.Files)
            Declare(_reads, files);
        return new AppInput(this);
    }

    public FileInput<T> ReadsSource<T>(AppFile<T> file)
        where T : class, IAppDocument => new(Declare(_sourceReads, file), fromSource: true);

    public FileSetInput<T> ReadsSource<T>(AppFileSet<T> files)
        where T : class, IAppDocument => new(Declare(_sourceReads, files), fromSource: true);

    public CSharpInput ReadsSource(CSharpFiles files) =>
        new(Declare(_sourceReads, Compiled(_sourceReads, files)), fromSource: true);

    public RawInput ReadsSource(RawFiles files) => new(Declare(_sourceReads, files), fromSource: true);

    public FileEdit<T> Edits<T>(AppFile<T> file)
        where T : class, IAppDocument => new(Declare(_edits, file));

    public FileSetEdit<T> Edits<T>(AppFileSet<T> files)
        where T : class, IAppDocument => new(Declare(_edits, files));

    public CSharpEdit Edits(CSharpFiles files) => new(Declare(_edits, Compiled(_reads, files)));

    public RawEdit Edits(RawFiles files) => new(Declare(_edits, files));

    /// <summary>
    /// Declares a derived value the migration needs, which is worked out from the app before the upgrade, before the
    /// migration runs.
    /// </summary>
    public Needed<T> Needs<T>(Derived<T> value)
        where T : class
    {
        Need(value);
        return new Needed<T>(this, value);
    }

    /// <summary>
    /// Names a migration that must have completed. When it has not, this one is blocked: it still runs, to say what
    /// it found, and its changes are not kept.
    /// </summary>
    public void Requires(string migrationId) => _requires.Add(migrationId);

    /// <summary>
    /// Names a migration whose changes this one works on: it runs after it, on what that migration kept, also when it
    /// ended for a person to finish. Only when that migration was blocked or failed is this one blocked.
    /// </summary>
    public void Follows(string migrationId) => _follows.Add(migrationId);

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
            [.. builder._needs.Distinct()],
            [.. builder._requires],
            [.. builder._follows],
            builder._run ?? throw new InvalidOperationException($"Migration '{migration.Id}' runs nothing.")
        );
    }

    // What a name in a file means depends on every file it is compiled with. So a migration that declares some files
    // of a project reads all of them, and needs the project.
    private CSharpFiles Compiled(List<AppFileKind> reads, CSharpFiles files)
    {
        if (files.Project is { } project)
        {
            Need(project);
            if (!ReferenceEquals(files.Compiled, files))
                reads.Add(files.Compiled);
        }
        return files;
    }

    private void Need(IDerived derived) => _needs.Add(derived);

    private Declared<TKind> Declare<TKind>(List<AppFileKind> declared, TKind kind)
        where TKind : AppFileKind
    {
        declared.Add(kind);
        return new Declared<TKind>(this, kind);
    }
}

/// <summary>A kind of file, and the declaration of the migration that declared it.</summary>
internal readonly record struct Declared<TKind>(MigrationBuilder By, TKind Kind)
    where TKind : AppFileKind;

/// <summary>Reaches a file a migration declared to read.</summary>
internal sealed class FileInput<T>
    where T : class, IAppDocument
{
    internal FileInput(Declared<AppFile<T>> declared, bool fromSource) =>
        (Declared, FromSource) = (declared, fromSource);

    internal Declared<AppFile<T>> Declared { get; }
    internal bool FromSource { get; }
}

/// <summary>Reaches the files of a set a migration declared to read.</summary>
internal sealed class FileSetInput<T>
    where T : class, IAppDocument
{
    internal FileSetInput(Declared<AppFileSet<T>> declared, bool fromSource) =>
        (Declared, FromSource) = (declared, fromSource);

    internal Declared<AppFileSet<T>> Declared { get; }
    internal bool FromSource { get; }
}

/// <summary>Reaches the description of the app a migration declared to read.</summary>
internal sealed class AppInput
{
    /// <summary>The files <see cref="AppDescriptionReader"/> reads an app's description from.</summary>
    internal static readonly ValueList<RawFiles> Files =
    [
        .. AppDescriptionReader.FilePatterns.Select(pattern => new RawFiles(pattern)),
    ];

    internal AppInput(MigrationBuilder by) => By = by;

    internal MigrationBuilder By { get; }
}

/// <summary>Reaches a file a migration declared to edit.</summary>
internal sealed class FileEdit<T>
    where T : class, IAppDocument
{
    internal FileEdit(Declared<AppFile<T>> declared) => Declared = declared;

    internal Declared<AppFile<T>> Declared { get; }
}

/// <summary>Reaches the files of a set a migration declared to edit.</summary>
internal sealed class FileSetEdit<T>
    where T : class, IAppDocument
{
    internal FileSetEdit(Declared<AppFileSet<T>> declared) => Declared = declared;

    internal Declared<AppFileSet<T>> Declared { get; }
}

/// <summary>What a migration declared.</summary>
internal sealed record MigrationDefinition(
    MigrationBuilder DeclaredIn,
    IMigration Migration,
    ValueList<AppFileKind> Reads,
    ValueList<AppFileKind> SourceReads,
    ValueList<AppFileKind> Edits,
    ValueList<IDerived> Needs,
    ValueList<string> Requires,
    ValueList<string> Follows,
    Action<MigrationRun> Run
)
{
    public string Id => Migration.Id;
    public string Name => Migration.Name;
}
