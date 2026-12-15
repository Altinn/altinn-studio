using System.Diagnostics.CodeAnalysis;
using System.Text;
using Altinn.Studio.Common.Domain.App;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.Cli.Upgrade;

/// <summary>
/// Some older C# sources have non-UTF-8 comments or literals. A compiler can recover their syntax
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

    public static bool TryRewrite(
        AppPath path,
        byte[] content,
        SyntaxTree originalTree,
        CompilationUnitSyntax root,
        [NotNullWhen(true)] out WorkspaceEdit.WriteFile? edit
    )
    {
        var input = content.AsSpan();
        using var bytes = new MemoryStream(input.Length);
        var cursor = 0;
        foreach (var change in root.SyntaxTree.GetChanges(originalTree))
        {
            var replacement = change.NewText ?? "";
            if (!Ascii.IsValid(input.Slice(change.Span.Start, change.Span.Length)) || !Ascii.IsValid(replacement))
            {
                edit = null;
                return false;
            }
            bytes.Write(input[cursor..change.Span.Start]);
            bytes.Write(Encoding.ASCII.GetBytes(replacement));
            cursor = change.Span.End;
        }
        bytes.Write(input[cursor..]);
        var result = bytes.ToArray();
        if (Encoding.UTF8.GetString(result) != root.ToFullString())
        {
            edit = null;
            return false;
        }
        edit = WorkspaceEdit.Replace(path, content, result);
        return true;
    }
}
