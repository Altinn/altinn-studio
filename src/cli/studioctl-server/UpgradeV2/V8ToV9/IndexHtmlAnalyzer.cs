using System.Text;
using System.Text.RegularExpressions;
using Acornima;
using Acornima.Ast;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>Frontend assets referenced by <c>Index.cshtml</c>, including local development overrides.</summary>
[Flags]
internal enum IndexFrameworkAssets
{
    None = 0,
    HostedScript = 1,
    LocalScript = 2,
    HostedStylesheet = 4,
    LocalStylesheet = 8,
    Scripts = HostedScript | LocalScript,
    Stylesheets = HostedStylesheet | LocalStylesheet,
}

internal sealed record IndexRazorDirective(bool IsCodeBlock, string Token, int Line, string Context);

internal sealed record IndexHtmlAnalysis(
    IndexFrameworkAssets FrameworkAssets,
    V9BrowserAssets Assets,
    ValueList<string> InlineStyles,
    ValueList<string> InlineScripts,
    bool HasUnexpectedElements
);

/// <summary>
/// Parses <c>App/views/Home/Index.cshtml</c> and separates standard v8 template markup from custom external assets and
/// inline CSS/JS blocks. Uses a strict whitelist: any unrecognized element or Razor directive flags the page for manual
/// review.
/// </summary>
internal static partial class IndexHtmlAnalyzer
{
    private static readonly string[] _boilerplateCss =
    [
        "html,body{height:100%;}",
        "html,body{height:100%}",
        "body,html{height:100%;}",
        "body,html{height:100%}",
    ];

    private static readonly HashSet<string> _knownWindowProperties = new(StringComparer.Ordinal)
    {
        "org",
        "app",
        "reportee",
        "featureToggles",
    };

    /// <summary>
    /// Razor directives that cannot move into static <c>assets.json</c>, ordered by control flow, expressions, then
    /// code blocks.
    /// </summary>
    public static ValueList<IndexRazorDirective> Directives(string content) =>
        [
            .. Matches(content, RazorControlFlowPattern(), isCodeBlock: false),
            .. Matches(content, RazorDangerousPattern(), isCodeBlock: false),
            .. Matches(content, RazorCodeBlockPattern(), isCodeBlock: true),
        ];

    /// <summary>Categorizes every HTML element of <c>Index.cshtml</c> after stripping Razor comments.</summary>
    public static IndexHtmlAnalysis Analyze(string content)
    {
        using var document = new HtmlParser().ParseDocument(RazorCommentPattern().Replace(content, string.Empty));
        var framework = IndexFrameworkAssets.None;
        var stylesheets = new List<V9BrowserStylesheet>();
        var scripts = new List<V9BrowserScript>();
        var inlineStyles = new List<string>();
        var inlineScripts = new List<string>();
        var hasUnexpected = false;

        foreach (var element in document.All)
        {
            if (IsStandardElement(element, out var asset))
                framework |= asset;
            else if (!TryAddCustomization(element, stylesheets, scripts, inlineStyles, inlineScripts))
                hasUnexpected = true;
        }

        return new IndexHtmlAnalysis(
            framework,
            new V9BrowserAssets([.. stylesheets], [.. scripts]),
            [.. inlineStyles],
            [.. inlineScripts],
            hasUnexpected
        );
    }

    private static IEnumerable<IndexRazorDirective> Matches(string content, Regex pattern, bool isCodeBlock)
    {
        var line = 1;
        var previous = 0;
        foreach (Match match in pattern.Matches(content))
        {
            line += content.AsSpan(previous, match.Index - previous).Count('\n');
            previous = match.Index;
            var start = Math.Max(0, match.Index - 10);
            var context = content.Substring(start, Math.Min(50, content.Length - start));
            yield return new IndexRazorDirective(isCodeBlock, match.Value, line, context);
        }
    }

    private static bool IsStandardElement(IElement element, out IndexFrameworkAssets asset)
    {
        asset = IndexFrameworkAssets.None;
        return element.TagName.ToLowerInvariant() switch
        {
            "html" => IsStandardHtml(element),
            "head" or "body" => true,
            "meta" => IsStandardMeta(element),
            "title" => !string.IsNullOrWhiteSpace(element.TextContent),
            "link" => IsStandardLink(element, out asset),
            "div" => IsStandardDiv(element),
            "script" => IsStandardScript(element, out asset),
            "style" => !string.IsNullOrWhiteSpace(element.TextContent) && IsExactTemplateCss(element.TextContent),
            _ => false,
        };
    }

    private static bool IsStandardHtml(IElement element)
    {
        var attrs = Attributes(element);
        return attrs.TryGetValue("lang", out var lang)
            && !string.IsNullOrEmpty(lang)
            && attrs.Keys.All(key => key is "lang" or "class");
    }

    private static bool IsStandardMeta(IElement element)
    {
        var attrs = Attributes(element);
        if (attrs.TryGetValue("charset", out var charset))
            return attrs.Count == 1 && charset.Equals("utf-8", StringComparison.OrdinalIgnoreCase);

        if (attrs.TryGetValue("name", out var name) && name.Equals("viewport", StringComparison.OrdinalIgnoreCase))
            return attrs.Count == 2
                && attrs.TryGetValue("content", out var content)
                && WhitespacePattern().Replace(content, "") == "width=device-width,initial-scale=1,shrink-to-fit=no";

        if (
            attrs.TryGetValue("http-equiv", out var httpEquiv)
            && httpEquiv.Equals("X-UA-Compatible", StringComparison.OrdinalIgnoreCase)
        )
            return attrs.Count == 2
                && attrs.TryGetValue("content", out var content)
                && content.Equals("IE=edge", StringComparison.OrdinalIgnoreCase);

        return false;
    }

    private static bool IsStandardLink(IElement element, out IndexFrameworkAssets asset)
    {
        asset = IndexFrameworkAssets.None;
        var attrs = Attributes(element);
        var rel = attrs.GetValueOrDefault("rel");
        var href = attrs.GetValueOrDefault("href");
        if (string.IsNullOrWhiteSpace(href))
            return false;

        if (rel?.Equals("icon", StringComparison.OrdinalIgnoreCase) == true)
            return href.Contains("favicon", StringComparison.OrdinalIgnoreCase);

        if (rel?.Equals("stylesheet", StringComparison.OrdinalIgnoreCase) == true)
        {
            if (FrameworkCssPattern().IsMatch(href))
            {
                asset = IndexFrameworkAssets.HostedStylesheet;
                return true;
            }

            if (LocalhostFrameworkCssPattern().IsMatch(href))
            {
                asset = IndexFrameworkAssets.LocalStylesheet;
                return true;
            }

            return AltinnDinFontCssPattern().IsMatch(href) || FortawesomeToolkitCssPattern().IsMatch(href);
        }

        return false;
    }

    private static bool IsStandardScript(IElement element, out IndexFrameworkAssets asset)
    {
        asset = IndexFrameworkAssets.None;
        var src = element.GetAttribute("src");
        if (string.IsNullOrWhiteSpace(src))
            return false;

        if (FrameworkJsPattern().IsMatch(src))
        {
            asset = IndexFrameworkAssets.HostedScript;
            return true;
        }

        if (LocalhostFrameworkJsPattern().IsMatch(src))
        {
            asset = IndexFrameworkAssets.LocalScript;
            return true;
        }

        return false;
    }

    private static bool IsStandardDiv(IElement element)
    {
        var id = element.GetAttribute("id");
        var className = element.GetAttribute("class") ?? string.Empty;
        var normalizedClass = NormalizeClassName(className);

        if (id?.Equals("root", StringComparison.OrdinalIgnoreCase) == true)
            return normalizedClass is "" or "d-flex flex-column media-body";

        if (string.IsNullOrEmpty(id) && normalizedClass == "d-flex flex-column media-body")
            return element.ParentElement?.TagName.Equals("body", StringComparison.OrdinalIgnoreCase) == true;

        if (string.IsNullOrEmpty(id) && string.IsNullOrEmpty(className))
            return element.QuerySelector("#root") is not null;

        return false;
    }

    private static bool TryAddCustomization(
        IElement element,
        List<V9BrowserStylesheet> stylesheets,
        List<V9BrowserScript> scripts,
        List<string> inlineStyles,
        List<string> inlineScripts
    )
    {
        switch (element.TagName.ToLowerInvariant())
        {
            case "link":
                var href = element.GetAttribute("href");
                if (
                    element.GetAttribute("rel")?.Equals("stylesheet", StringComparison.OrdinalIgnoreCase) != true
                    || string.IsNullOrWhiteSpace(href)
                )
                    return false;

                stylesheets.Add(
                    new V9BrowserStylesheet(
                        href,
                        crossorigin: element.HasAttribute("crossorigin"),
                        integrity: element.GetAttribute("integrity"),
                        media: element.GetAttribute("media")
                    )
                );
                return true;

            case "script":
                var src = element.GetAttribute("src");
                if (!string.IsNullOrWhiteSpace(src))
                {
                    var scriptType =
                        element.GetAttribute("type")?.Equals("module", StringComparison.OrdinalIgnoreCase) == true
                            ? V9BrowserScriptType.Module
                            : (V9BrowserScriptType?)null;
                    scripts.Add(
                        new V9BrowserScript(
                            src,
                            type: scriptType,
                            isAsync: element.HasAttribute("async"),
                            defer: element.HasAttribute("defer"),
                            nomodule: element.HasAttribute("nomodule"),
                            crossorigin: element.HasAttribute("crossorigin"),
                            integrity: element.GetAttribute("integrity")
                        )
                    );
                    return true;
                }

                var script = element.TextContent.Trim();
                if (script.Length == 0)
                    return false;

                var (isStandardScript, cleanedScript) = AnalyzeInlineScript(script);
                if (!isStandardScript)
                    inlineScripts.Add(cleanedScript ?? script);
                return true;

            case "style":
                var css = element.TextContent.Trim();
                if (css.Length == 0)
                    return false;

                var (isStandardStyle, cleanedCss) = AnalyzeInlineStyle(css);
                // Exact template styles were matched by IsStandardElement; another style block with no extractable
                // custom rule cannot be safely dropped (e.g. unclosed rules or duplicated boilerplate).
                if (isStandardStyle)
                    return false;

                inlineStyles.Add(cleanedCss ?? css);
                return true;

            default:
                return false;
        }
    }

    private static (bool IsStandard, string? CleanedContent) AnalyzeInlineScript(string script)
    {
        var normalized = WhitespacePattern().Replace(script, "");
        if (
            normalized.Equals("loadScript();", StringComparison.OrdinalIgnoreCase)
            || normalized.Equals("loadScript()", StringComparison.OrdinalIgnoreCase)
        )
            return (true, null);

        try
        {
            var statements = new Parser().ParseScript(script).Body.ToList();
            if (statements.Count == 0)
                return (false, null);

            var loadScript = statements
                .OfType<FunctionDeclaration>()
                .FirstOrDefault(f => f.Id?.Name.Equals("loadScript", StringComparison.OrdinalIgnoreCase) == true);
            if (loadScript is not null)
                return (IsStandardLoadScript(loadScript, statements), null);

            if (statements.All(IsBoilerplateStatement))
                return (true, null);

            var custom = statements
                .Where(s => !IsBoilerplateStatement(s))
                .Select(s => script.Substring(s.Range.Start, s.Range.End - s.Range.Start))
                .ToList();
            var cleaned = custom.Count == 0 ? null : string.Join("\n\n", custom).Trim();
            if (WindowAssignments(statements).Any(name => !_knownWindowProperties.Contains(name)))
                return (false, cleaned);

            return string.IsNullOrWhiteSpace(cleaned) ? (true, null) : (false, cleaned);
        }
        catch (Exception)
        {
            return (false, null);
        }
    }

    private static bool IsStandardLoadScript(FunctionDeclaration loadScript, List<Statement> allStatements)
    {
        if (allStatements.Exists(s => s != loadScript && !IsBoilerplateStatement(s)))
            return false;

        var body = loadScript.Body.Body.ToList();
        var assignments = WindowAssignments(body).ToArray();
        return assignments.Contains("org", StringComparer.Ordinal)
            && assignments.Contains("app", StringComparer.Ordinal)
            && assignments.All(name => _knownWindowProperties.Contains(name))
            && body.TrueForAll(IsBoilerplateStatement);
    }

    private static IEnumerable<string> WindowAssignments(List<Statement> statements)
    {
        foreach (var statement in statements)
        {
            if (WindowProperty(statement) is { } name)
                yield return name;
        }
    }

    private static string? WindowProperty(Statement statement) =>
        statement
            is ExpressionStatement
            {
                Expression: AssignmentExpression
                {
                    Left: MemberExpression { Object: Identifier { Name: "window" }, Property: Identifier property },
                },
            }
            ? property.Name
            : null;

    private static bool IsBoilerplateStatement(Statement statement)
    {
        if (WindowProperty(statement) is { } property)
            return _knownWindowProperties.Contains(property);

        if (
            statement is ExpressionStatement { Expression: CallExpression { Callee: Identifier callee } }
            && callee.Name.Equals("loadScript", StringComparison.OrdinalIgnoreCase)
        )
            return true;

        if (statement is EmptyStatement)
            return true;

        return statement is VariableDeclaration declaration
            && declaration.Declarations.Any(d => d.Id is Identifier { Name: "appId" });
    }

    private static bool IsExactTemplateCss(string css) => _boilerplateCss.Contains(NormalizeCss(css));

    private static (bool IsStandard, string? CleanedContent) AnalyzeInlineStyle(string css)
    {
        var rules = ParseCssRules(css);
        if (rules.Count == 0)
            return (false, null);

        var custom = rules.Where(r => !_boilerplateCss.Contains(r.Normalized)).ToList();
        if (custom.Count == 0)
            return (true, null);

        return (false, string.Join("\n\n", custom.Select(r => r.Original)).Trim());
    }

    private static List<(string Original, string Normalized)> ParseCssRules(string css)
    {
        var rules = new List<(string Original, string Normalized)>();
        var current = new StringBuilder();
        var depth = 0;
        foreach (var ch in css)
        {
            current.Append(ch);
            if (ch == '{')
                depth++;
            else if (ch == '}')
            {
                depth--;
                if (depth == 0)
                {
                    var rule = current.ToString().Trim();
                    if (!string.IsNullOrWhiteSpace(rule))
                        rules.Add((rule, NormalizeCss(rule)));
                    current.Clear();
                }
            }
        }
        return rules;
    }

    private static string NormalizeCss(string rule) => WhitespacePattern().Replace(rule, "").ToLowerInvariant();

    private static string NormalizeClassName(string className) =>
        string.IsNullOrWhiteSpace(className)
            ? ""
            : string.Join(
                " ",
                className
                    .Split(' ', StringSplitOptions.RemoveEmptyEntries)
                    .Select(c => c.Trim().ToLowerInvariant())
                    .Order(StringComparer.Ordinal)
            );

    private static Dictionary<string, string> Attributes(IElement element) =>
        element.Attributes.ToDictionary(a => a.Name.ToLowerInvariant(), a => a.Value);

    [GeneratedRegex(
        @"@(?<directive>if|else|for|foreach|while|switch|try|catch|finally|lock|code)\b",
        RegexOptions.IgnoreCase
    )]
    private static partial Regex RazorControlFlowPattern();

    [GeneratedRegex(
        @"@(?<directive>Html\.|await[\s(]|functions\s*\{|section\s+\w|addTagHelper|inherits\s|model\s)",
        RegexOptions.IgnoreCase
    )]
    private static partial Regex RazorDangerousPattern();

    [GeneratedRegex(@"@\{")]
    private static partial Regex RazorCodeBlockPattern();

    [GeneratedRegex(@"@\*.*?\*@", RegexOptions.Singleline)]
    private static partial Regex RazorCommentPattern();

    [GeneratedRegex(
        @"^https://altinncdn\.no/toolkits/altinn-app-frontend/[^/]+/altinn-app-frontend\.js$",
        RegexOptions.IgnoreCase
    )]
    private static partial Regex FrameworkJsPattern();

    [GeneratedRegex(
        @"^https://altinncdn\.no/toolkits/altinn-app-frontend/[^/]+/altinn-app-frontend\.css$",
        RegexOptions.IgnoreCase
    )]
    private static partial Regex FrameworkCssPattern();

    [GeneratedRegex(@"^https://altinncdn\.no/fonts/altinn-din/altinn-din\.css$", RegexOptions.IgnoreCase)]
    private static partial Regex AltinnDinFontCssPattern();

    [GeneratedRegex(@"^https://altinncdn\.no/toolkits/fortawesome/", RegexOptions.IgnoreCase)]
    private static partial Regex FortawesomeToolkitCssPattern();

    [GeneratedRegex(@"^https?://localhost(:\d+)?/altinn-app-frontend\.js$", RegexOptions.IgnoreCase)]
    private static partial Regex LocalhostFrameworkJsPattern();

    [GeneratedRegex(@"^https?://localhost(:\d+)?/altinn-app-frontend\.css$", RegexOptions.IgnoreCase)]
    private static partial Regex LocalhostFrameworkCssPattern();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespacePattern();
}
