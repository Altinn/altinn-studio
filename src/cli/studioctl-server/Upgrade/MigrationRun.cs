using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.Cli.Upgrade;

/// <summary>
/// One run of a migration: the files it declared, opened from the snapshots it runs on, and what it reports. A
/// migration changes nothing here. It writes through writers into the files it opened, and says which files to
/// create, delete and move. The engine collects that when the run is over, so a run does not see its own changes in
/// what it opens next.
/// </summary>
internal sealed class MigrationRun
{
    private readonly MigrationDefinition _definition;
    private readonly AppSnapshot _app;
    private readonly AppSnapshot _source;
    private readonly Derivations _derived;
    private readonly List<Finding> _findings = [];

    // By the handle that opened them, so that a file opened twice is one file with one set of changes.
    private readonly Dictionary<object, ValueList<Opened>> _opened = [];
    private readonly List<Opened> _created = [];

    internal MigrationRun(
        MigrationDefinition definition,
        AppSnapshot app,
        AppSnapshot source,
        Derivations derived,
        CancellationToken token
    )
    {
        _definition = definition;
        _app = app;
        _source = source;
        _derived = derived;
        Token = token;
    }

    public CancellationToken Token { get; }

    internal IReadOnlyList<Finding> Findings => _findings;

    /// <summary>The file, or <c>null</c> when the app has none.</summary>
    public ReadFile<T>? Read<T>(FileInput<T> input)
        where T : class, IAppDocument =>
        Read<T>(input.Declared.By, input.Declared.Kind, input.FromSource) is [var file] ? file : null;

    /// <summary>The files of the set that the app has, in the order of their paths.</summary>
    public ValueList<ReadFile<T>> Read<T>(FileSetInput<T> input)
        where T : class, IAppDocument => Read<T>(input.Declared.By, input.Declared.Kind, input.FromSource);

    /// <summary>The C# files of the set that the app has, in the order of their paths.</summary>
    public ValueList<CSharpSource> Read(CSharpInput input)
    {
        Declared(input.Declared.By);
        var kind = input.Declared.Kind;
        var app = input.FromSource ? _source : _app;
        var code = Compiled(app, kind);
        return
        [
            .. app.Find(kind.Pattern)
                .Select(file =>
                {
                    var tree = code.Tree(file);
                    return new CSharpSource(file.Path, Root(tree), code, tree);
                }),
        ];
    }

    /// <summary>The raw files of the set that the app has, in the order of their paths.</summary>
    public ValueList<RawSource> Read(RawInput input)
    {
        Declared(input.Declared.By);
        var app = input.FromSource ? _source : _app;
        return [.. app.Find(input.Declared.Kind.Pattern).Select(file => new RawSource(file.Path, file.Content.Bytes))];
    }

    /// <summary>
    /// The app as the migrations before this one left it, as the domain model describes it. Every run on the same
    /// state of the app gets the same description.
    /// </summary>
    public AppDescription Read(AppInput input)
    {
        Declared(input.By);
        return _app.Description;
    }

    /// <summary>The file, with the changes made to it in this run, or <c>null</c> when the app has none.</summary>
    public OpenFile<T>? Open<T>(FileEdit<T> edit)
        where T : class, IAppDocument =>
        Open<T>(edit, edit.Declared.By, edit.Declared.Kind) is [var file] ? file : null;

    /// <summary>
    /// The files of the set that the app has, in the order of their paths, each with the changes made to it in this
    /// run.
    /// </summary>
    public ValueList<OpenFile<T>> Open<T>(FileSetEdit<T> edit)
        where T : class, IAppDocument => Open<T>(edit, edit.Declared.By, edit.Declared.Kind);

    /// <summary>
    /// The C# files of the set that the app has, in the order of their paths, each with the tree this run has given
    /// it.
    /// </summary>
    public ValueList<CSharpFile> Open(CSharpEdit edit)
    {
        Declared(edit.Declared.By);
        var kind = edit.Declared.Kind;
        if (!_opened.TryGetValue(edit, out var opened))
        {
            var code = Compiled(_app, kind);
            opened =
            [
                .. _app.Find(kind.Pattern)
                    .Select(file =>
                    {
                        var tree = code.Tree(file);
                        var open = new CSharpFile(file.Path, kind, CSharp(kind, file.Content), Root(tree), code, tree);
                        return new Opened(open, kind, file.Content);
                    }),
            ];
            _opened.Add(edit, opened);
        }
        return [.. opened.Select(file => (CSharpFile)file.File)];
    }

    /// <summary>
    /// The raw files of the set that the app has, in the order of their paths, each with the bytes this run has given
    /// it.
    /// </summary>
    public ValueList<RawFile> Open(RawEdit edit)
    {
        Declared(edit.Declared.By);
        var kind = edit.Declared.Kind;
        if (!_opened.TryGetValue(edit, out var opened))
        {
            opened =
            [
                .. _app.Find(kind.Pattern)
                    .Select(file => new Opened(new RawFile(file.Path, file.Content.Bytes), kind, file.Content)),
            ];
            _opened.Add(edit, opened);
        }
        return [.. opened.Select(file => (RawFile)file.File)];
    }

    /// <summary>Creates the file, which the app must not have, with a text that is then changed through writers.</summary>
    public OpenFile<T> Create<T>(FileEdit<T> edit, TextContent content)
        where T : class, IAppDocument =>
        Create<T>(edit.Declared.By, edit.Declared.Kind, AppPath.Parse(edit.Declared.Kind.Pattern.Value), content);

    /// <summary>
    /// Creates a file of the set at a path, which the app must have no file at, with a text that is then changed
    /// through writers.
    /// </summary>
    public OpenFile<T> Create<T>(FileSetEdit<T> edit, AppPath path, TextContent content)
        where T : class, IAppDocument => Create<T>(edit.Declared.By, edit.Declared.Kind, path, content);

    /// <summary>
    /// Creates a C# file of the set at a path, which the app must have no file at. It is not compiled in this run, so
    /// it has no semantics here.
    /// </summary>
    public CSharpFile Create(CSharpEdit edit, AppPath path, string code)
    {
        Declared(edit.Declared.By);
        var kind = edit.Declared.Kind;
        Free(kind, path);
        var created = new AppFileContent(TextContent.From(code));
        var document = CSharp(kind, created);
        var options = Project(kind)?.ParseOptions ?? CSharpDocument.WithoutProject;
        var file = new CSharpFile(path, kind, document, Root(document.Tree(options, path)), null);
        _created.Add(new Opened(file, kind, null) { Created = created });
        return file;
    }

    /// <summary>Creates a raw file of the set at a path, which the app must have no file at.</summary>
    public RawFile Create(RawEdit edit, AppPath path, ReadOnlyMemory<byte> bytes)
    {
        Declared(edit.Declared.By);
        var kind = edit.Declared.Kind;
        Free(kind, path);
        var copy = bytes.ToArray();
        var file = new RawFile(path, copy);
        _created.Add(new Opened(file, kind, null) { Created = new AppFileContent(() => copy) });
        return file;
    }

    /// <summary>Deletes a file this run opened or created.</summary>
    public void Delete(IOpenFile file) => Find(file).Deleted = true;

    /// <summary>
    /// Moves a file this run opened or created to another path of its kind, which the app must have no file at. What
    /// the run changed in the file moves with it.
    /// </summary>
    public void Move(IOpenFile file, AppPath to)
    {
        var opened = Find(file);
        Free(opened.Kind, to);
        opened.Target = to;
    }

    /// <summary>The derived value, or <c>null</c> when it turned out to have none.</summary>
    public T? Get<T>(Needed<T> needed)
        where T : class
    {
        Declared(needed.By);
        return _derived.Get(needed.Derived);
    }

    public void Report(Finding finding) => _findings.Add(finding);

    // What the run leaves otherwise than it found it: each file with the content it had, or none when the run created
    // it, and the content it has now, or none when the run deleted it.
    internal ValueList<FileWrite> Writes()
    {
        var writes = new List<FileWrite>();
        foreach (var opened in _opened.Values.SelectMany(files => files).Concat(_created))
        {
            var path = opened.File.Path;
            if (opened.Deleted)
            {
                if (opened.Before is not null)
                    writes.Add(new FileWrite(path, opened.Before, null));
                continue;
            }

            var changed = opened.File.Changed();
            if (opened.Before is null)
            {
                writes.Add(new FileWrite(opened.Target, null, changed ?? opened.Created));
            }
            else if (opened.Target != path)
            {
                writes.Add(new FileWrite(path, opened.Before, null));
                writes.Add(new FileWrite(opened.Target, null, changed ?? opened.Before));
            }
            else if (changed is not null)
            {
                writes.Add(new FileWrite(path, opened.Before, changed));
            }
        }
        return [.. writes];
    }

    private ValueList<ReadFile<T>> Read<T>(MigrationBuilder declaredBy, AppFileKind kind, bool fromSource)
        where T : class, IAppDocument
    {
        Declared(declaredBy);
        var app = fromSource ? _source : _app;
        return [.. app.Find(kind.Pattern).Select(file => new ReadFile<T>(file.Path, Document<T>(kind, file.Content)))];
    }

    private ValueList<OpenFile<T>> Open<T>(object handle, MigrationBuilder declaredBy, AppFileKind kind)
        where T : class, IAppDocument
    {
        Declared(declaredBy);
        if (!_opened.TryGetValue(handle, out var opened))
        {
            opened =
            [
                .. _app.Find(kind.Pattern)
                    .Select(file =>
                    {
                        var document = Document<T>(kind, file.Content);
                        return new Opened(new OpenFile<T>(file.Path, document, document.Edit()), kind, file.Content);
                    }),
            ];
            _opened.Add(handle, opened);
        }
        return [.. opened.Select(file => (OpenFile<T>)file.File)];
    }

    private OpenFile<T> Create<T>(MigrationBuilder declaredBy, AppFileKind kind, AppPath path, TextContent content)
        where T : class, IAppDocument
    {
        Declared(declaredBy);
        Free(kind, path);
        var created = new AppFileContent(content);
        var document = Document<T>(kind, created);
        var file = new OpenFile<T>(path, document, document.Edit());
        _created.Add(new Opened(file, kind, null) { Created = created });
        return file;
    }

    private void Declared(MigrationBuilder by)
    {
        if (!ReferenceEquals(by, _definition.DeclaredIn))
            throw new InvalidOperationException($"Migration '{_definition.Id}' did not declare that file.");
    }

    private Opened Find(IOpenFile file) =>
        _opened
            .Values.SelectMany(files => files)
            .Concat(_created)
            .FirstOrDefault(opened => ReferenceEquals(opened.File, file))
        ?? throw new InvalidOperationException($"This run did not open {file.Path}.");

    // A path is free for a file of a kind when it is a path of that kind and nothing is or will be there.
    private void Free(AppFileKind kind, AppPath path)
    {
        if (!kind.Pattern.Matches(path, ignoreCase: true))
            throw new InvalidOperationException(
                $"{path} is not a path of {kind.Pattern}, which the migration declared."
            );
        if (
            _app.Find(path) is not null
            || _opened
                .Values.SelectMany(files => files)
                .Concat(_created)
                .Any(opened => !opened.Deleted && opened.Target == path)
        )
            throw new InvalidOperationException($"The app has a file at {path}.");
    }

    // The engine opens every declared file before a migration runs, and does not run it when one cannot be opened.
    private static T Document<T>(AppFileKind kind, AppFileContent content)
        where T : class, IAppDocument =>
        content.Open(kind) as T ?? throw new InvalidOperationException($"The content is not a file of {kind.Pattern}.");

    private static CSharpDocument CSharp(CSharpFiles kind, AppFileContent content) =>
        content.Open(kind) as CSharpDocument ?? throw new InvalidOperationException("The content is not C# source.");

    private CSharpProject? Project(CSharpFiles kind) =>
        kind.Project is { } project ? _derived.Get(project)?.Project : null;

    private CompiledCode Compiled(AppSnapshot app, CSharpFiles kind) => CompiledCode.Of(app, kind, Project(kind));

    private static CompilationUnitSyntax Root(SyntaxTree tree) =>
        tree.GetRoot() as CompilationUnitSyntax ?? throw new InvalidOperationException("The tree is not of a C# file.");

    // A file of the run: as it was opened or created, and what the run asked to become of it.
    private sealed class Opened(IOpenFile file, AppFileKind kind, AppFileContent? before)
    {
        public IOpenFile File { get; } = file;
        public AppFileKind Kind { get; } = kind;

        // The content the app has for it, or null for a file the run created.
        public AppFileContent? Before { get; } = before;

        // The content a file the run created was created with.
        public AppFileContent? Created { get; init; }
        public AppPath Target { get; set; } = file.Path;
        public bool Deleted { get; set; }
    }
}

/// <summary>A file a migration reads: the path the app has it at, and its document.</summary>
internal sealed record ReadFile<T>(AppPath Path, T Document)
    where T : class, IAppDocument;

/// <summary>
/// A file a migration edits: the path the app has it at, its document, and the changes to it, which the writers of
/// the document write into.
/// </summary>
internal sealed record OpenFile<T>(AppPath Path, T Document, AppFileEdit Edit) : IOpenFile
    where T : class, IAppDocument
{
    AppFileContent? IOpenFile.Changed() =>
        Edit.ToContent() is var text && text.Equals(Document.Content) ? null : new AppFileContent(text);
}

/// <summary>A file a run opened or created, whatever kind of document it has.</summary>
internal interface IOpenFile
{
    AppPath Path { get; }

    /// <summary>The content the run gave the file, or <c>null</c> when it left the file as it was.</summary>
    AppFileContent? Changed();
}

/// <summary>
/// One file as a migration run left it: the content it had, or none when the run created it, and the content it has
/// now, or none when the run deleted it.
/// </summary>
internal sealed record FileWrite(AppPath Path, AppFileContent? Before, AppFileContent? After);
