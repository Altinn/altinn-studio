using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.StudioctlServer.Upgrades.Migrations.v8Tov9.CSharpApiMigration;

/// <summary>
/// Some older sources have non-UTF-8 comments or literals. A compiler can recover their syntax
/// without knowing their encoding. Only use its offsets when each character occupies exactly one
/// byte. Copy unchanged spans verbatim so a decoder's replacement characters never reach disk.
/// </summary>
internal static class AsciiSourceEdits
{
    public static CompilationUnitSyntax? TryRead(byte[] bytes, CompilationUnitSyntax? compiled)
    {
        if (bytes.AsSpan().Contains((byte)0) || Encoding.UTF8.GetCharCount(bytes) != bytes.Length)
            return null;
        var text = Encoding.UTF8.GetString(bytes);
        var root = compiled ?? CSharpSyntaxTree.ParseText(text).GetCompilationUnitRoot();
        if (root.ContainsDiagnostics || (compiled is not null && compiled.ToFullString() != text))
            return null;
        return root;
    }

    public static DocumentEdit Rewrite(ScannedCSharpFile file, CompilationUnitSyntax root)
    {
        var input = file.Content.AsSpan();
        using var bytes = new MemoryStream(input.Length);
        var cursor = 0;
        foreach (var change in root.SyntaxTree.GetChanges(file.Root.SyntaxTree))
        {
            var replacement = change.NewText ?? "";
            if (!Ascii.IsValid(input.Slice(change.Span.Start, change.Span.Length)) || !Ascii.IsValid(replacement))
                throw new InvalidDataException($"Save {file.RelativePath} as UTF-8 before changing non-ASCII source.");
            bytes.Write(input[cursor..change.Span.Start]);
            bytes.Write(Encoding.ASCII.GetBytes(replacement));
            cursor = change.Span.End;
        }
        bytes.Write(input[cursor..]);
        var result = bytes.ToArray();
        if (Encoding.UTF8.GetString(result) != root.ToFullString())
            throw new InvalidDataException(
                $"The byte edits did not reproduce the proposed C# syntax in {file.RelativePath}."
            );
        return new DocumentEdit(file.Path, file.Content, result);
    }
}
