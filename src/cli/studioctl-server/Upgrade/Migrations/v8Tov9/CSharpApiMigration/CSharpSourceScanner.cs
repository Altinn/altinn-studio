using Altinn.Studio.Common.Domain.App;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.CSharpApiMigration;

/// <summary>
/// A single app C# source file, parsed once and shared across the v8-&gt;v9 C# API migration steps so
/// they don't each re-read and re-parse the same trees.
/// </summary>
internal sealed class ScannedCSharpFile
{
    private readonly CSharpSourceScanner _owner;

    internal ScannedCSharpFile(
        CSharpSourceScanner owner,
        AppPath path,
        string relativePath,
        AppPath evidencePath,
        CompilationUnitSyntax root,
        byte[] content,
        TextFile? document = null,
        SyntaxTree? original = null
    )
    {
        _owner = owner;
        Path = path;
        RelativePath = relativePath;
        EvidencePath = evidencePath;
        Root = root;
        Content = content;
        Document = document;
        Original = original ?? root.SyntaxTree;
    }

    /// <summary>Canonical workspace path to the file.</summary>
    public AppPath Path { get; }

    /// <summary>POSIX path relative to the project directory (e.g. <c>logic/Handler.cs</c>).</summary>
    public string RelativePath { get; }

    /// <summary>Repository-rooted path used in <see cref="UpgradeEvidence"/>.</summary>
    public AppPath EvidencePath { get; }

    /// <summary>The parsed compilation unit.</summary>
    public CompilationUnitSyntax Root { get; }

    /// <summary>
    /// The semantic model for this file, when the upgrade obtained a compilation of the app against
    /// its current (v8) packages — <c>null</c> otherwise, in which case a consumer falls back to the
    /// syntax-based heuristics. Only valid for nodes reached from <see cref="Root"/>.
    /// </summary>
    public SemanticModel? SemanticModel => _owner.GetSemanticModel(this);

    // Bind the edit to the bytes that were parsed. A later read could accidentally claim
    // a concurrent change as the input to a rewrite of an older syntax tree.
    internal byte[] Content { get; }
    internal TextFile? Document { get; }
    internal bool IsUtf8 => Document is not null;
    internal SyntaxTree Original { get; }
    private IList<TextChange>? _changes;

    /// <summary>Record the location before a rewrite can move the node or retire its file.</summary>
    public CSharpLocation At(SyntaxNode node) => AtPosition(node.SpanStart);

    /// <summary>A site can also be inside trivia, such as a disabled preprocessor branch.</summary>
    public CSharpLocation AtPosition(int position)
    {
        var line = Root.SyntaxTree.GetText().Lines.GetLineFromPosition(position).LineNumber + 1;
        return new CSharpLocation(RelativePath, line, OriginalLineAt(position, line));
    }

    /// <summary>
    /// Evidence points into the checkout the user inspected, even after a rewrite removed imports.
    /// Map unchanged spans back through Roslyn's edits. Generated spans only have a file location.
    /// </summary>
    private int OriginalLineAt(int position, int currentLine)
    {
        if (Root.SyntaxTree == Original)
            return currentLine;

        _changes ??= Root.SyntaxTree.GetChanges(Original);
        var offset = 0;
        foreach (var change in _changes)
        {
            var start = change.Span.Start + offset;
            if (position < start)
                break;
            var length = change.NewText?.Length ?? 0;
            if (position < start + length)
                return 0;
            offset += length - change.Span.Length;
        }
        return Original.GetText().Lines.GetLineFromPosition(position - offset).LineNumber + 1;
    }
}

/// <summary>
/// The single stateful view of the app's C# source shared by every v8-&gt;v9 C# migration step:
/// enumerates and parses the source files once, optionally pairs them with a semantic
/// <see cref="Compilation"/> of the app against its current (v8) packages, and keeps both in sync as
/// rewriters modify files through <see cref="Update"/>.
/// The terminal <see cref="GeneratedTypeReferenceFinalizer"/> consumes this annotated v8 snapshot and
/// proposes target-compilation simplifications as staged edits; the scanner is not used after that pass.
/// <para>
/// The compilation is optional by design — obtaining one requires a restore and a design-time build
/// that can fail for reasons outside the upgrade's control (the app does not compile, no matching
/// SDK/targeting pack, offline). Detection then degrades to the syntax-based heuristics in
/// <see cref="CSharpSyntaxQueries"/>, which deliberately over-report rather than miss real breakage.
/// Build output (<c>bin</c>/<c>obj</c>) is skipped.
/// </para>
/// </summary>
internal sealed class CSharpSourceScanner
{
    private readonly Dictionary<AppPath, WorkspaceEdit>? _edits;
    private readonly List<UpgradeFinding> _pendingFindings = [];
    private readonly HashSet<string> _nonAsciiRewriteBlocked = new(StringComparer.Ordinal);
    private readonly List<string> _unsupportedEncoding = [];
    private readonly UpgradeApp _app;
    private readonly Lazy<List<ScannedCSharpFile>> _files;
    private readonly Dictionary<ScannedCSharpFile, SyntaxTree> _trees = new();
    private readonly Dictionary<ScannedCSharpFile, SemanticModel> _semanticModels = new();
    private CSharpSourceScanner? _pristine;
    private Compilation? _compilation;

    /// <param name="app">
    /// The app workspace whose <see cref="UpgradeApp.ProjectDirectory"/> is scanned recursively for <c>*.cs</c> files.
    /// </param>
    /// <param name="compilation">
    /// A compilation of the app against its current (v8) packages, or <c>null</c> for syntax-only
    /// scanning. Files on disk that are not part of the compilation (for example excluded by the
    /// csproj) still get syntax-based scanning; they just carry no semantic model.
    /// </param>
    public CSharpSourceScanner(UpgradeApp app, Compilation? compilation = null)
    {
        _edits = new();
        _app = app;
        _compilation = compilation;
        _files = new Lazy<List<ScannedCSharpFile>>(Load);
    }

    /// <summary>Convenience factory that scans the project directory of <paramref name="app"/>.</summary>
    public static CSharpSourceScanner ForProject(UpgradeApp app, Compilation? compilation = null) =>
        new(app, compilation);

    internal UpgradeApp App => _app;

    // Several syntax passes in a rule can edit the same document. Keep the original
    // bytes as the precondition and only publish the last revision of each file.
    private void Propose(WorkspaceEdit edit)
    {
        if (_edits is null)
            throw new InvalidOperationException("The pristine detection view is read-only.");
        if (_edits.TryGetValue(edit.Path, out var prior))
        {
            edit = (prior, edit) switch
            {
                (WorkspaceEdit.WriteFile priorWrite, WorkspaceEdit.WriteFile { Expected: { } nextExpected } nextWrite)
                    when priorWrite.Proposed.AsSpan().SequenceEqual(nextExpected) => priorWrite with
                {
                    Proposed = nextWrite.Proposed,
                },
                (WorkspaceEdit.WriteFile { Expected: { } original } priorWrite, WorkspaceEdit.DeleteFile nextDelete)
                    when priorWrite.Proposed.AsSpan().SequenceEqual(nextDelete.Expected) => WorkspaceEdit.Delete(
                    edit.Path,
                    original
                ),
                _ => throw new InvalidDataException($"Conflicting C# revisions for {edit.Path.Value}."),
            };
        }
        _edits[edit.Path] = edit;
    }

    internal MigrationResult Complete() => new(findings: TakeFindings(), edits: TakeEdits());

    internal MigrationResult Complete(MigrationResult result) => result.WithAdditional(TakeFindings(), TakeEdits());

    private IReadOnlyList<UpgradeFinding> TakeFindings()
    {
        if (_pendingFindings.Count == 0)
            return [];
        var batch = _pendingFindings.ToArray();
        _pendingFindings.Clear();
        return batch;
    }

    private IReadOnlyList<WorkspaceEdit> TakeEdits()
    {
        if (_edits is not { Count: > 0 })
            return [];
        var batch = _edits.Values.ToArray();
        _edits.Clear();
        return batch;
    }

    /// <summary>The parsed app source files (lazily loaded on first access).</summary>
    public IReadOnlyList<ScannedCSharpFile> Files => _files.Value;

    internal IReadOnlyList<string> UnsupportedEncoding
    {
        get
        {
            _ = Files;
            return _unsupportedEncoding;
        }
    }

    /// <summary>Whether files carry semantic models (see <see cref="ScannedCSharpFile.SemanticModel"/>).</summary>
    public bool HasSemanticModels => _compilation is not null;

    /// <summary>
    /// The view semantic <em>detection</em> must bind against: the pre-rewrite state, frozen
    /// automatically the moment the first rewriter goes through <see cref="Update"/>. The rewriters
    /// move code toward v9 (the IServiceTask namespace rewrite above all), after which the v8
    /// compilation can no longer bind the very names the detectors look for — keeping the models
    /// "current" would make detection silently blind exactly where it matters. While nothing has been
    /// rewritten — or without semantic models, where syntax detection deliberately reads the rewritten
    /// source — this is the scanner itself.
    /// </summary>
    public CSharpSourceScanner PristineView => _pristine ?? this;

    private CSharpSourceScanner Snapshot()
    {
        var files = new List<ScannedCSharpFile>(Files.Count);
        var snapshot = new CSharpSourceScanner(_app, _compilation, files);
        snapshot._unsupportedEncoding.AddRange(_unsupportedEncoding);
        foreach (var file in Files)
        {
            var copy = new ScannedCSharpFile(
                snapshot,
                file.Path,
                file.RelativePath,
                file.EvidencePath,
                file.Root,
                file.Content,
                file.Document
            );
            files.Add(copy);
            if (_trees.TryGetValue(file, out var tree))
            {
                snapshot._trees[copy] = tree;
            }
        }

        return snapshot;
    }

    private CSharpSourceScanner(UpgradeApp app, Compilation? compilation, List<ScannedCSharpFile> files)
    {
        _app = app;
        _compilation = compilation;
        _files = new Lazy<List<ScannedCSharpFile>>(() => files);
    }

    /// <summary>
    /// Proposes a rewritten root and updates the scanner's view of the file — including the
    /// compilation, so semantic models stay current for every step that runs after a rewriter. Returns
    /// the replacement <see cref="ScannedCSharpFile"/>; the argument instance is stale afterwards.
    /// </summary>
    public ScannedCSharpFile Update(ScannedCSharpFile file, CompilationUnitSyntax newRoot)
    {
        if (_edits is null)
        {
            // Writing through the frozen view would put pre-rewrite content back on disk over the
            // rewriters' output. The view exists for read-only detection.
            throw new InvalidOperationException("The pristine detection view cannot be written through.");
        }

        var files = _files.Value;
        var index = files.IndexOf(file);
        if (index < 0)
        {
            throw new ArgumentException($"File is not part of this scanner: {file.Path.Value}", nameof(file));
        }

        WorkspaceEdit.WriteFile? edit;
        if (file.Document is { } document)
        {
            edit = document.ReplaceVerbatim(newRoot.ToFullString());
        }
        else if (
            !AsciiSourceEdits.TryRewrite(file.Path, file.Content, file.Root.SyntaxTree, newRoot, out var asciiEdit)
        )
        {
            if (_nonAsciiRewriteBlocked.Add(file.RelativePath))
            {
                var evidence = UpgradeEvidence.File(file.EvidencePath);
                _pendingFindings.Add(
                    UpgradeFinding.Manual(
                        "v9.csharp.encoding",
                        $"Save {file.RelativePath} as UTF-8 and rerun the upgrade. A C# rewrite touched non-ASCII source and was skipped.",
                        [evidence]
                    )
                );
            }
            return file;
        }
        else
        {
            edit = asciiEdit;
        }

        // Freeze the pristine view before the first rewrite lands. Only meaningful with semantic
        // models — without them detection reads the live (rewritten) source, as it always has.
        if (_compilation is not null)
        {
            _pristine ??= Snapshot();
        }

        var content = edit?.Proposed ?? file.Content;
        if (edit is not null)
            Propose(edit);

        return ReplaceEntry(files, index, file, newRoot, content);
    }

    /// <summary>
    /// Refreshes a file already rewritten by a non-C# migration (such as calculation processor
    /// registration in <c>Program.cs</c>) so subsequent C# passes observe the updated syntax tree.
    /// </summary>
    internal void SyncExternalEdit(AppPath path, CompilationUnitSyntax newRoot, byte[] newBytes)
    {
        if (!_files.IsValueCreated)
            return;

        var files = _files.Value;
        var index = files.FindIndex(f => string.Equals(f.Path.Value, path.Value, _app.PathComparison));
        if (index < 0)
            return;

        ReplaceEntry(files, index, files[index], newRoot, newBytes);
    }

    private ScannedCSharpFile ReplaceEntry(
        List<ScannedCSharpFile> files,
        int index,
        ScannedCSharpFile file,
        CompilationUnitSyntax newRoot,
        byte[] content
    )
    {
        var document = new AppFile(file.Path, content).TryAsText(out var nextDoc) ? nextDoc : null;
        if (_compilation is not null && _trees.Remove(file, out var oldTree))
        {
            // Re-rooting the existing tree keeps the compilation's reference graph intact while the
            // canonical root (the tree's own) is what keeps node-identity checks inside the semantic
            // model valid.
            var newTree = oldTree.WithRootAndOptions(newRoot, oldTree.Options);
            var canonicalRoot = (CompilationUnitSyntax)newTree.GetRoot();
            ChangeCompilation(_compilation.ReplaceSyntaxTree(oldTree, newTree));

            var updatedFile = new ScannedCSharpFile(
                this,
                file.Path,
                file.RelativePath,
                file.EvidencePath,
                canonicalRoot,
                content,
                document,
                file.Original
            );
            _trees[updatedFile] = newTree;
            files[index] = updatedFile;
            return updatedFile;
        }

        var updated = new ScannedCSharpFile(
            this,
            file.Path,
            file.RelativePath,
            file.EvidencePath,
            newRoot,
            content,
            document,
            file.Original
        );
        files[index] = updated;
        return updated;
    }

    /// <summary>
    /// Proposes deletion and removes a file from the scanner's view, including the compilation and the pristine
    /// detection view, so no detector reports code that no longer exists.
    /// </summary>
    public void Remove(ScannedCSharpFile file)
    {
        if (file.Document is null)
            throw new InvalidDataException($"Save {file.RelativePath} as UTF-8 before deleting it.");
        if (_edits is null || !_files.Value.Remove(file))
        {
            throw new ArgumentException($"File is not part of this scanner: {file.Path.Value}", nameof(file));
        }

        Propose(file.Document.Delete());
        if (_compilation is not null && _trees.Remove(file, out var tree))
        {
            ChangeCompilation(_compilation.RemoveSyntaxTrees(tree));
        }

        _pristine?._files.Value.RemoveAll(pristineFile => pristineFile.Path == file.Path);
    }

    private void ChangeCompilation(Compilation compilation)
    {
        // Even an untouched caller binds to symbols from the previous compilation. Rebind on
        // demand so symbol comparisons across files always see the same version of the app.
        _compilation = compilation;
        _semanticModels.Clear();
    }

    internal SemanticModel? GetSemanticModel(ScannedCSharpFile file)
    {
        if (_semanticModels.TryGetValue(file, out var cached))
        {
            return cached;
        }

        if (_compilation is null || !_trees.TryGetValue(file, out var tree))
        {
            return null;
        }

        var model = _compilation.GetSemanticModel(tree);
        _semanticModels[file] = model;
        return model;
    }

    private List<ScannedCSharpFile> Load()
    {
        var files = new List<ScannedCSharpFile>();
        if (!_app.DirectoryExists(_app.ProjectDirectory))
        {
            return files;
        }

        var paths = _app.EnumerateFiles(_app.ProjectDirectory, "*.cs", recursive: true, skipBuildOutput: true);
        var treesByPath = _app.MatchExternalPaths(paths, _compilation?.SyntaxTrees ?? [], static tree => tree.FilePath);
        foreach (var path in paths)
        {
            // A compiler can recover from bad input using replacement characters. A source
            // editor must never persist that recovery or delete a file it could not read.
            if (_app.Read(path) is not { } appFile)
                continue;
            var actualPath = appFile.Path;
            var relativePath =
                _app.ProjectDirectory is { } dir && actualPath.RelativeTo(dir, _app.PathComparison) is { } rel
                    ? rel.Value
                    : actualPath.Value;
            var bytes = appFile.Bytes.ToArray();
            treesByPath.TryGetValue(path, out var tree);
            var root = tree?.GetCompilationUnitRoot();
            if (appFile.TryAsText(out var document))
            {
                root ??= CSharpSyntaxTree.ParseText(document.Text).GetCompilationUnitRoot();
            }
            else
            {
                root = AsciiSourceEdits.TryRead(bytes, root);
                if (root is null)
                {
                    _unsupportedEncoding.Add(relativePath);
                    continue;
                }
            }
            var file = new ScannedCSharpFile(
                this,
                actualPath,
                relativePath,
                _app.EvidencePath(actualPath),
                root,
                bytes,
                document
            );
            files.Add(file);
            if (tree is not null)
                _trees[file] = tree;
        }

        return files;
    }
}
