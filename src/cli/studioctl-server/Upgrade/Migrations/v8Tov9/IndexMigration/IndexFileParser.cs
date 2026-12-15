using System.Text.RegularExpressions;
using AngleSharp.Html.Dom;
using AngleSharp.Html.Parser;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.IndexMigration;

internal enum RazorKind
{
    ControlFlow,
    Expression,
    CodeBlock,
}

// Context is a source excerpt for the local client. Evidence records just the source line.
internal sealed record RazorDirective(RazorKind Kind, string Token, int Line, string Context);

internal static partial class IndexFileParser
{
    // Razor control flow is invisible to the HTML parser. Keep the original diagnostic order
    // within and across the three kinds of syntax.
    internal static IEnumerable<RazorDirective> Directives(string content) =>
        Matches(content, RazorControlFlowPattern(), RazorKind.ControlFlow)
            .Concat(Matches(content, RazorDangerousPattern(), RazorKind.Expression))
            .Concat(Matches(content, RazorCodeBlockPattern(), RazorKind.CodeBlock));

    // Razor comments can hide whole elements. Exclude them from the markup passed to AngleSharp.
    internal static Task<IHtmlDocument> Parse(string content, CancellationToken token) =>
        new HtmlParser().ParseDocumentAsync(RazorCommentPattern().Replace(content, string.Empty), token);

    private static IEnumerable<RazorDirective> Matches(string content, Regex pattern, RazorKind kind)
    {
        var line = 1;
        var previous = 0;
        foreach (Match match in pattern.Matches(content))
        {
            line += content.AsSpan(previous, match.Index - previous).Count('\n');
            previous = match.Index;
            var start = Math.Max(0, match.Index - 10);
            var context = content.Substring(start, Math.Min(50, content.Length - start));
            yield return new RazorDirective(kind, match.Value, line, context);
        }
    }

    /// <summary>
    /// Matches Razor control flow directives: @if, @else, @for, @foreach, @while, @switch, @try, @lock, @code
    /// Does NOT match @using (import), @inject, @ViewBag, etc. which are safe/expected
    /// </summary>
    [GeneratedRegex(
        @"@(?<directive>if|else|for|foreach|while|switch|try|catch|finally|lock|code)\b",
        RegexOptions.IgnoreCase
    )]
    private static partial Regex RazorControlFlowPattern();

    /// <summary>
    /// Matches additional dangerous Razor patterns that block migration:
    /// @Html. (HTML helper methods), @await (async expressions), @functions (embedded functions),
    /// @section (named sections), @addTagHelper (tag helper registration),
    /// @inherits (base class directive), @model (model directive)
    /// </summary>
    [GeneratedRegex(
        @"@(?<directive>Html\.|await[\s(]|functions\s*\{|section\s+\w|addTagHelper|inherits\s|model\s)",
        RegexOptions.IgnoreCase
    )]
    private static partial Regex RazorDangerousPattern();

    /// <summary>
    /// Matches Razor code blocks: @{ ... }
    /// </summary>
    [GeneratedRegex(@"@\{")]
    private static partial Regex RazorCodeBlockPattern();

    /// <summary>
    /// Matches Razor comments: @* ... *@
    /// These can span multiple lines and contain any content including HTML elements.
    /// Uses non-greedy matching to handle multiple comments in the same file.
    /// </summary>
    [GeneratedRegex(@"@\*.*?\*@", RegexOptions.Singleline)]
    private static partial Regex RazorCommentPattern();
}
