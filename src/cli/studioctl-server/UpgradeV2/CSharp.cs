using System.Text;
using System.Text.Unicode;
using Altinn.Studio.Common.Domain.App;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Altinn.Studio.Cli.UpgradeV2;

/// <summary>
/// C# source files of an app, by where they are. A migration gets each as its syntax tree, and changes it by giving
/// it another tree. The compiler's own tree is the document here, so no parser or writer stands between.
/// </summary>
internal sealed class CSharpFiles(string pattern) : AppFileKind(new FilePattern(pattern))
{
    internal override object Open(ReadOnlySpan<byte> utf8) => CSharpDocument.Parse(utf8.ToArray());
}

/// <summary>
/// A C# file as the compiler reads it. A file that is not UTF-8 is read in the encoding the compiler falls back to,
/// and is written in the encoding it was read in.
/// </summary>
internal sealed class CSharpDocument
{
    private static readonly CSharpParseOptions _options = new(LanguageVersion.Preview);
    private static readonly UTF8Encoding _utf8 = new(encoderShouldEmitUTF8Identifier: false);

    private CSharpDocument(CompilationUnitSyntax root, Encoding encoding)
    {
        Root = root;
        Encoding = encoding;
    }

    public CompilationUnitSyntax Root { get; }

    private Encoding Encoding { get; }

    public static CSharpDocument Parse(byte[] bytes)
    {
        // The compiler reads a byte order mark, and takes a file without one to be UTF-8. A file that is not is read
        // as Latin-1, which has a character for every byte, so that writing it gives back every byte not changed.
        Encoding? encoding = HasByteOrderMark(bytes) || Utf8.IsValid(bytes) ? null : Encoding.Latin1;
        var text = SourceText.From(bytes, bytes.Length, encoding);
        var root = CSharpSyntaxTree.ParseText(text, _options).GetCompilationUnitRoot();
        return new CSharpDocument(root, text.Encoding ?? _utf8);
    }

    private static bool HasByteOrderMark(ReadOnlySpan<byte> bytes) =>
        bytes is [0xEF, 0xBB, 0xBF, ..] or [0xFF, 0xFE, ..] or [0xFE, 0xFF, ..];

    // The file with another tree. It keeps the tree itself, with the annotations a later migration looks for, which
    // the text does not have.
    public AppFileContent With(CSharpFiles kind, CompilationUnitSyntax root)
    {
        byte[] bytes = [.. Encoding.GetPreamble(), .. Encoding.GetBytes(root.ToFullString())];
        return new AppFileContent(bytes, kind, new CSharpDocument(root, Encoding));
    }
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

/// <summary>A C# file a migration reads: the path the app has it at, and its syntax tree.</summary>
internal sealed record CSharpSource(AppPath Path, CompilationUnitSyntax Root);

/// <summary>
/// A C# file a migration edits: the path the app has it at, and its syntax tree, which the migration replaces with
/// the tree it wants the file to have.
/// </summary>
internal sealed class CSharpFile : IOpenFile
{
    private readonly CSharpFiles _kind;
    private readonly CSharpDocument _document;

    internal CSharpFile(AppPath path, CSharpFiles kind, CSharpDocument document)
    {
        Path = path;
        _kind = kind;
        _document = document;
        Root = document.Root;
    }

    public AppPath Path { get; }

    /// <summary>The tree as the run has left it so far.</summary>
    public CompilationUnitSyntax Root { get; private set; }

    /// <summary>Gives the file another tree.</summary>
    public void Replace(CompilationUnitSyntax root) => Root = root;

    AppFileContent? IOpenFile.Changed() =>
        ReferenceEquals(Root, _document.Root) || Root.IsEquivalentTo(_document.Root)
            ? null
            : _document.With(_kind, Root);
}
