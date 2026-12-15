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
    private readonly Dictionary<object, Opened?> _opened = [];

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
        where T : class, IAppDocument
    {
        Declared(input.Owner);
        var app = input.FromSource ? _source : _app;
        return app.Find(input.File.Path) is { } found
            ? new ReadFile<T>(found.Path, Document(input.File, found.Content))
            : null;
    }

    /// <summary>The file, with the changes made to it in this run, or <c>null</c> when the app has none.</summary>
    public OpenFile<T>? Open<T>(FileEdit<T> edit)
        where T : class, IAppDocument
    {
        Declared(edit.Owner);
        if (!_opened.TryGetValue(edit, out var opened))
        {
            if (_app.Find(edit.File.Path) is { } found)
            {
                var document = Document(edit.File, found.Content);
                opened = new Opened(new OpenFile<T>(found.Path, document, document.Edit()), found.Content);
            }
            _opened.Add(edit, opened);
        }
        return (OpenFile<T>?)opened?.File;
    }

    public void Report(Finding finding) => _findings.Add(finding);

    // Each file the run left with another text than it had.
    internal ValueList<FileWrite> Writes() =>
        [
            .. _opened
                .Values.OfType<Opened>()
                .Select(opened => (opened, After: opened.File.Edit.ToContent()))
                .Where(file => !file.After.Equals(file.opened.File.Content))
                .Select(file => new FileWrite(file.opened.File.Path, file.opened.Before, new(file.After))),
        ];

    private void Declared(MigrationBuilder owner)
    {
        if (!ReferenceEquals(owner, _definition.Builder))
            throw new InvalidOperationException($"Migration '{_definition.Id}' did not declare that file.");
    }

    // The engine opens every declared file before a migration runs, and does not run it when one cannot be opened.
    private static T Document<T>(AppFile<T> file, AppFileContent content)
        where T : class, IAppDocument =>
        content.Open(file) as T ?? throw new InvalidOperationException($"{file.Path} cannot be opened.");

    private sealed record Opened(IOpenFile File, AppFileContent Before);
}

/// <summary>A file a migration reads.</summary>
internal sealed record ReadFile<T>(AppPath Path, T Document)
    where T : class, IAppDocument;

/// <summary>A file a migration edits. Writers of the document write into <see cref="Edit"/>.</summary>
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
