using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.Unicode;
using Altinn.Studio.Common.Domain.App;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Altinn.Studio.Cli.Upgrade;

/// <summary>
/// C# source files of an app, by where they are. A migration gets each as its syntax tree, and changes it by giving
/// it another tree. The compiler's own tree is the document here, so no parser or writer stands between.
/// <para>
/// Files that a project compiles are parsed as that project says, and come with what the names in them mean: the
/// compiler's semantic model, of all the files together, with the references of the project.
/// </para>
/// </summary>
internal sealed class CSharpFiles : AppFileKind
{
    private readonly CSharpFiles? _among;

    /// <param name="pattern">Where the files are.</param>
    /// <param name="compiledAs">The project that compiles them, or none for files read as syntax only.</param>
    public CSharpFiles(string pattern, Derived<ProjectAnalysis>? compiledAs = null)
        : base(new FilePattern(pattern))
    {
        Project = compiledAs;
    }

    private CSharpFiles(string pattern, CSharpFiles among)
        : base(new FilePattern(pattern))
    {
        _among = among;
        Project = among.Project;
    }

    /// <summary>
    /// Some of these files, at the paths of a pattern that names no others. They are still compiled with the rest, so
    /// a name in one of them means what it means in the whole.
    /// </summary>
    public CSharpFiles Only(string pattern) => new(pattern, Compiled);

    internal Derived<ProjectAnalysis>? Project { get; }

    // The files that are compiled together, which these are some of.
    internal CSharpFiles Compiled => _among ?? this;

    internal override AppFileKind OpenedAs => Compiled;

    internal override object Open(ReadOnlySpan<byte> utf8) => CSharpDocument.Read(utf8.ToArray());
}

/// <summary>
/// How a project compiles the code of an app: how a file is parsed, and a compilation that has everything of the
/// project but the code in the app, which is its options, its references and the code the build adds.
/// </summary>
/// <param name="parseOptions">How a file of the project is parsed.</param>
/// <param name="withoutCode">The compilation of the project, without the code in the app.</param>
/// <param name="notCompiled">The files of the app that the project leaves out, which have no semantics.</param>
/// <param name="sourceTrees">Syntax trees already parsed when loading the project, keyed by path and content.</param>
internal sealed class CSharpProject(
    CSharpParseOptions parseOptions,
    CSharpCompilation withoutCode,
    IReadOnlySet<AppPath>? notCompiled = null,
    IReadOnlyDictionary<AppPath, (AppFileContent Content, SyntaxTree Tree)>? sourceTrees = null
)
{
    public CSharpParseOptions ParseOptions => parseOptions;
    public CSharpCompilation WithoutCode => withoutCode;

    public bool Compiles(AppPath file) => notCompiled?.Contains(file) != true;

    internal bool TryGetSourceTree(SnapshotFile file, CSharpDocument document, [NotNullWhen(true)] out SyntaxTree? tree)
    {
        if (
            sourceTrees is not null
            && sourceTrees.TryGetValue(file.Path, out var entry)
            && ReferenceEquals(entry.Content, file.Content)
            // Build targets can rewrite files in the private folder before MSBuild reads them.
            && parseOptions.Equals(entry.Tree.Options)
            && document.Matches(entry.Tree)
        )
        {
            tree = entry.Tree;
            return true;
        }
        tree = null;
        return false;
    }
}

/// <summary>
/// A C# file: its text, or the tree a migration gave it. A file that is not UTF-8 is read in the encoding the
/// compiler falls back to, and is written in the encoding it was read in.
/// </summary>
internal sealed class CSharpDocument
{
    /// <summary>How a file is parsed when no project says how.</summary>
    public static readonly CSharpParseOptions WithoutProject = new(LanguageVersion.Preview);

    private static readonly UTF8Encoding _utf8 = new(encoderShouldEmitUTF8Identifier: false);

    private readonly SourceText? _text;
    private readonly CompilationUnitSyntax? _root;
    private readonly Encoding _encoding;
    private readonly ConcurrentDictionary<(CSharpParseOptions Options, string Path), SyntaxTree> _trees = new();

    private CSharpDocument(SourceText text)
    {
        _text = text;
        _encoding = text.Encoding ?? _utf8;
    }

    private CSharpDocument(CompilationUnitSyntax root, Encoding encoding)
    {
        _root = root;
        _encoding = encoding;
    }

    public static CSharpDocument Read(byte[] bytes)
    {
        // The compiler reads a byte order mark, and takes a file without one to be UTF-8. A file that is not is read
        // as Latin-1, which has a character for every byte, so that writing it gives back every byte not changed.
        Encoding? encoding = HasByteOrderMark(bytes) || Utf8.IsValid(bytes) ? null : Encoding.Latin1;
        return new CSharpDocument(SourceText.From(bytes, bytes.Length, encoding));
    }

    /// <summary>
    /// The tree of the file, parsed as the options say, for the path the app has it at. A tree a migration gave the
    /// file is kept as it is, with the annotations a later migration looks for, which the text does not have.
    /// </summary>
    public SyntaxTree Tree(CSharpParseOptions options, AppPath path) =>
        _trees.GetOrAdd(
            (options, path.Value),
            static (key, document) =>
                document._root is { } root
                    ? CSharpSyntaxTree.Create(root, key.Options, key.Path, document._encoding)
                    : CSharpSyntaxTree.ParseText(
                        document._text ?? throw new InvalidOperationException("The file has neither text nor tree."),
                        key.Options,
                        key.Path
                    ),
            this
        );

    /// <summary>The file with another tree.</summary>
    public AppFileContent With(CSharpFiles kind, CompilationUnitSyntax root)
    {
        byte[] bytes = [.. _encoding.GetPreamble(), .. _encoding.GetBytes(root.ToFullString())];
        return new AppFileContent(bytes, kind, new CSharpDocument(root, _encoding));
    }

    internal bool Matches(SyntaxTree tree) => _text?.ContentEquals(tree.GetText()) == true;

    internal static bool IsUnicode(ReadOnlySpan<byte> bytes) => HasByteOrderMark(bytes) || Utf8.IsValid(bytes);

    private static bool HasByteOrderMark(ReadOnlySpan<byte> bytes) =>
        bytes is [0xEF, 0xBB, 0xBF, ..] or [0xFF, 0xFE, ..] or [0xFE, 0xFF, ..];
}

/// <summary>
/// The C# files of one snapshot that are compiled together: the tree of each, and what the names in them mean when
/// there is a project to say it.
/// </summary>
internal sealed class CompiledCode : ISnapshotView
{
    private readonly CSharpFiles _kind;
    private readonly CSharpProject? _project;
    private readonly ImmutableDictionary<string, (SnapshotFile File, SyntaxTree Tree)> _byPath;
    private readonly Lazy<CSharpCompilation?> _compilation;
    private readonly ConcurrentDictionary<SyntaxTree, SemanticModel> _semantics = new();

    private CompiledCode(AppSnapshot app, CSharpFiles kind, CSharpProject? project)
    {
        _kind = kind;
        _project = project;
        var options = project?.ParseOptions ?? CSharpDocument.WithoutProject;
        var files = app.Find(kind.Pattern);
        var trees = new SyntaxTree[files.Count];
        Parallel.For(0, files.Count, index => trees[index] = ParseTree(kind, project, options, files[index]));
        var comparer = app.IgnoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var builder = ImmutableDictionary.CreateBuilder<string, (SnapshotFile, SyntaxTree)>(comparer);
        for (var i = 0; i < files.Count; i++)
            builder[files[i].Path.Value] = (files[i], trees[i]);
        _byPath = builder.ToImmutable();
        _compilation = CreateFullCompilation(_project, _byPath);
    }

    private CompiledCode(
        CSharpFiles kind,
        CSharpProject? project,
        ImmutableDictionary<string, (SnapshotFile File, SyntaxTree Tree)> byPath,
        Lazy<CSharpCompilation?> compilation
    )
    {
        _kind = kind;
        _project = project;
        _byPath = byPath;
        _compilation = compilation;
    }

    /// <summary>The files of a kind in a snapshot, with the files they are compiled with, as a project compiles them.</summary>
    public static CompiledCode Of(AppSnapshot app, CSharpFiles kind, CSharpProject? project) =>
        app.View((kind.Compiled, project), snapshot => new CompiledCode(snapshot, kind.Compiled, project));

    public SyntaxTree Tree(SnapshotFile file) =>
        _byPath.TryGetValue(file.Path.Value, out var entry) && ReferenceEquals(entry.File.Content, file.Content)
            ? entry.Tree
            : throw new InvalidOperationException($"{file.Path} is not one of the files of {_kind.Pattern}.");

    /// <summary>What the names in a tree mean, or <c>null</c> when no project compiles the file.</summary>
    public SemanticModel? Semantics(SyntaxTree tree) =>
        _compilation.Value is { } compilation && compilation.ContainsSyntaxTree(tree)
            ? _semantics.GetOrAdd(tree, static (key, compiled) => compiled.GetSemanticModel(key), compilation)
            : null;

    bool ISnapshotView.AffectedBy(AppPath path, bool ignoreCase) => _kind.Pattern.Matches(path, ignoreCase);

    ISnapshotView ISnapshotView.Update(IReadOnlyList<(AppPath Path, SnapshotFile? Updated)> changes, bool ignoreCase)
    {
        var options = _project?.ParseOptions ?? CSharpDocument.WithoutProject;
        var builder = _byPath.ToBuilder();
        var treeOps = new List<(SyntaxTree OldTree, SyntaxTree? NewTree)>(changes.Count);
        var addedTree = false;
        var anyChange = false;
        foreach (var (path, updated) in changes)
        {
            var hadOld = builder.TryGetValue(path.Value, out var oldEntry);
            if (updated is null)
            {
                if (!hadOld)
                    continue;
                builder.Remove(path.Value);
                anyChange = true;
                if (_project?.Compiles(oldEntry.File.Path) == true)
                    treeOps.Add((oldEntry.Tree, null));
            }
            else
            {
                if (hadOld && ReferenceEquals(oldEntry.File.Content, updated.Content))
                    continue;
                var newTree = ParseTree(_kind, _project, options, updated);
                builder[path.Value] = (updated, newTree);
                anyChange = true;
                var oldCompiled = hadOld && _project?.Compiles(oldEntry.File.Path) == true ? oldEntry.Tree : null;
                var newCompiled = _project?.Compiles(updated.Path) == true ? newTree : null;
                if (oldCompiled is not null)
                    treeOps.Add((oldCompiled, newCompiled));
                else if (newCompiled is not null)
                    addedTree = true;
            }
        }

        if (!anyChange)
            return this;

        var nextByPath = builder.ToImmutable();
        // Roslyn uses tree order for members of partial types. AddSyntaxTrees appends, so rebuild in path
        // order when inserting a file. Replacements and removals preserve that order.
        Lazy<CSharpCompilation?> nextCompilation;
        if (!addedTree && treeOps.Count == 0)
            nextCompilation = _compilation;
        else if (!addedTree && treeOps.Count <= 16 && _compilation.IsValueCreated && _compilation.Value is { } prev)
            nextCompilation = new Lazy<CSharpCompilation?>(() => ApplyTreeOps(prev, treeOps));
        else
            nextCompilation = CreateFullCompilation(_project, nextByPath);

        return new CompiledCode(_kind, _project, nextByPath, nextCompilation);
    }

    private static CSharpCompilation ApplyTreeOps(
        CSharpCompilation compilation,
        List<(SyntaxTree OldTree, SyntaxTree? NewTree)> ops
    )
    {
        var current = compilation;
        foreach (var (oldTree, newTree) in ops)
        {
            current = newTree is null
                ? current.RemoveSyntaxTrees(oldTree)
                : current.ReplaceSyntaxTree(oldTree, newTree);
        }
        return current;
    }

    private static Lazy<CSharpCompilation?> CreateFullCompilation(
        CSharpProject? project,
        ImmutableDictionary<string, (SnapshotFile File, SyntaxTree Tree)> byPath
    ) =>
        new(() =>
            project?.WithoutCode.AddSyntaxTrees(
                byPath
                    .Values.Where(entry => project.Compiles(entry.File.Path))
                    .OrderBy(entry => entry.File.Path)
                    .Select(entry => entry.Tree)
            )
        );

    private static SyntaxTree ParseTree(
        CSharpFiles kind,
        CSharpProject? project,
        CSharpParseOptions options,
        SnapshotFile file
    )
    {
        var document = Document(kind, file);
        return project is not null && project.TryGetSourceTree(file, document, out var cached)
            ? cached
            : document.Tree(options, file.Path);
    }

    private static CSharpDocument Document(CSharpFiles kind, SnapshotFile file) =>
        file.Content.Open(kind) as CSharpDocument
        ?? throw new InvalidOperationException("The content is not C# source.");
}

/// <summary>Reaches the C# files a migration declared to read.</summary>
internal sealed class CSharpInput
{
    internal CSharpInput(Declared<CSharpFiles> declared, bool fromSource) =>
        (Declared, FromSource) = (declared, fromSource);

    internal Declared<CSharpFiles> Declared { get; }
    internal bool FromSource { get; }
}

/// <summary>Reaches the C# files a migration declared to edit.</summary>
internal sealed class CSharpEdit
{
    internal CSharpEdit(Declared<CSharpFiles> declared) => Declared = declared;

    internal Declared<CSharpFiles> Declared { get; }
}

/// <summary>
/// A C# file a migration reads: the path the app has it at, its syntax tree, and what the names in the tree mean, or
/// <c>null</c> when the file has no project or the project could not be loaded.
/// </summary>
internal sealed class CSharpSource
{
    private readonly CompiledCode? _code;
    private readonly SyntaxTree? _tree;
    private SemanticModel? _semantics;
    private int _semanticsLoaded;

    public CSharpSource(AppPath path, CompilationUnitSyntax root, SemanticModel? semantics)
    {
        Path = path;
        Root = root;
        _semantics = semantics;
        _semanticsLoaded = 1;
    }

    internal CSharpSource(AppPath path, CompilationUnitSyntax root, CompiledCode code, SyntaxTree tree)
    {
        Path = path;
        Root = root;
        _code = code;
        _tree = tree;
    }

    public AppPath Path { get; }
    public CompilationUnitSyntax Root { get; }

    public SemanticModel? Semantics
    {
        get
        {
            if (Volatile.Read(ref _semanticsLoaded) == 0)
            {
                _semantics = _code is not null && _tree is not null ? _code.Semantics(_tree) : null;
                Volatile.Write(ref _semanticsLoaded, 1);
            }
            return _semantics;
        }
    }
}

/// <summary>
/// A C# file a migration edits: the path the app has it at, and its syntax tree, which the migration replaces with
/// the tree it wants the file to have.
/// </summary>
internal sealed class CSharpFile : IOpenFile
{
    public static int Line(SyntaxNodeOrToken node) =>
        (node.GetLocation() ?? throw new InvalidOperationException()).GetLineSpan().StartLinePosition.Line + 1;

    public static Evidence At(AppPath path, SyntaxNodeOrToken node, string symbol) => new(path, Line(node), symbol);

    private readonly CSharpFiles _kind;
    private readonly CSharpDocument _document;
    private readonly CompilationUnitSyntax _opened;
    private readonly CompiledCode? _code;
    private readonly SyntaxTree? _tree;
    private SemanticModel? _semantics;
    private int _semanticsLoaded;

    internal CSharpFile(
        AppPath path,
        CSharpFiles kind,
        CSharpDocument document,
        CompilationUnitSyntax root,
        SemanticModel? semantics
    )
    {
        Path = path;
        _kind = kind;
        _document = document;
        _opened = root;
        Root = root;
        _semantics = semantics;
        _semanticsLoaded = 1;
    }

    internal CSharpFile(
        AppPath path,
        CSharpFiles kind,
        CSharpDocument document,
        CompilationUnitSyntax root,
        CompiledCode code,
        SyntaxTree tree
    )
    {
        Path = path;
        _kind = kind;
        _document = document;
        _opened = root;
        Root = root;
        _code = code;
        _tree = tree;
    }

    public AppPath Path { get; }

    /// <summary>The tree as the run has left it so far.</summary>
    public CompilationUnitSyntax Root { get; private set; }

    /// <summary>
    /// What the names mean in the tree the file was opened with, or <c>null</c> when the file has no project or the
    /// project could not be loaded. It answers for the nodes of that tree only, so ask before replacing it.
    /// </summary>
    public SemanticModel? Semantics
    {
        get
        {
            if (Volatile.Read(ref _semanticsLoaded) == 0)
            {
                _semantics = _code is not null && _tree is not null ? _code.Semantics(_tree) : null;
                Volatile.Write(ref _semanticsLoaded, 1);
            }
            return _semantics;
        }
    }

    /// <summary>Gives the file another tree.</summary>
    public void Replace(CompilationUnitSyntax root) => Root = root;

    AppFileContent? IOpenFile.Changed() =>
        ReferenceEquals(Root, _opened) || Root.IsEquivalentTo(_opened) ? null : _document.With(_kind, Root);
}
