using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2;

/// <summary>
/// One run of a migration: the files it declared, opened from the snapshots it runs on, and what it reports. A
/// migration changes nothing here. It writes through writers into the files it opened, and the engine collects that
/// when the run is over.
/// </summary>
internal sealed class MigrationRun
{
    private readonly MigrationDefinition _definition;
    private readonly AppSnapshot _app;
    private readonly AppSnapshot _source;
    private readonly List<Finding> _findings = [];

    // By the handle that opened them, so that a file opened twice is one file with one set of changes.
    private readonly Dictionary<object, ValueList<Opened>> _opened = [];

    internal MigrationRun(MigrationDefinition definition, AppSnapshot app, AppSnapshot source, CancellationToken token)
    {
        _definition = definition;
        _app = app;
        _source = source;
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

    public void Report(Finding finding) => _findings.Add(finding);

    // Each file the run left with another text than it had.
    internal ValueList<FileWrite> Writes() =>
        [
            .. _opened
                .Values.SelectMany(files => files)
                .Select(opened => (opened, After: opened.File.Edit.ToContent()))
                .Where(file => !file.After.Equals(file.opened.File.Content))
                .Select(file => new FileWrite(file.opened.File.Path, file.opened.Before, new(file.After))),
        ];

    private ValueList<ReadFile<T>> Read<T>(MigrationBuilder declaredBy, AppFileKind kind, bool fromSource)
        where T : class, IAppDocument
    {
        Declared(declaredBy);
        var app = fromSource ? _source : _app;
        return [.. app.Find(kind.Pattern).Select(file => new ReadFile<T>(file.Path, Document<T>(kind, file)))];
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
                        var document = Document<T>(kind, file);
                        return new Opened(new OpenFile<T>(file.Path, document, document.Edit()), file.Content);
                    }),
            ];
            _opened.Add(handle, opened);
        }
        return [.. opened.Select(file => (OpenFile<T>)file.File)];
    }

    private void Declared(MigrationBuilder by)
    {
        if (!ReferenceEquals(by, _definition.DeclaredIn))
            throw new InvalidOperationException($"Migration '{_definition.Id}' did not declare that file.");
    }

    // The engine opens every declared file before a migration runs, and does not run it when one cannot be opened.
    private static T Document<T>(AppFileKind kind, SnapshotFile file)
        where T : class, IAppDocument =>
        file.Content.Open(kind) as T ?? throw new InvalidOperationException($"{file.Path} cannot be opened.");

    private sealed record Opened(IOpenFile File, AppFileContent Before);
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
    TextContent IOpenFile.Content => Document.Content;
}

internal interface IOpenFile
{
    AppPath Path { get; }
    TextContent Content { get; }
    AppFileEdit Edit { get; }
}

/// <summary>One file as a migration run left it.</summary>
internal sealed record FileWrite(AppPath Path, AppFileContent Before, AppFileContent After);
