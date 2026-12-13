using System.Text.RegularExpressions;
using Acornima;
using Acornima.Ast;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.IndexMigration;

/// <summary>
/// Analyzes inline scripts using AST parsing for strict template matching.
/// Uses a whitelist approach: only exact known patterns are considered standard.
/// </summary>
internal static partial class StrictScriptAnalyzer
{
    /// <summary>
    /// Analyzes an inline script and returns detailed analysis result
    /// </summary>
    public static InlineAnalysis Analyze(string scriptContent)
    {
        if (string.IsNullOrWhiteSpace(scriptContent))
        {
            return new InlineAnalysis(InlineClassification.Empty);
        }

        var normalized = WhitespacePattern().Replace(scriptContent, "");

        // Quick check: loadScript(); call only
        if (IsLoadScriptCallOnly(normalized))
        {
            return new InlineAnalysis(InlineClassification.LoadScriptCall);
        }

        // Use AST parsing for detailed analysis
        return AnalyzeWithAst(scriptContent);
    }

    private static InlineAnalysis AnalyzeWithAst(string scriptContent)
    {
        try
        {
            var parser = new Parser();
            var program = parser.ParseScript(scriptContent);
            var statements = program.Body.ToList();

            if (statements.Count == 0)
            {
                return new InlineAnalysis(InlineClassification.NoStatements);
            }

            // Check if this is a loadScript function definition
            var loadScriptFunc = FindLoadScriptFunction(statements);
            if (loadScriptFunc != null)
            {
                return AnalyzeLoadScriptFunction(loadScriptFunc, statements);
            }

            // Analyze as inline init script
            return AnalyzeInlineInitScript(scriptContent, statements);
        }
        catch (Exception)
        {
            // If we can't parse it, it's not a known pattern
            return new InlineAnalysis(InlineClassification.UnparsedScript);
        }
    }

    private static FunctionDeclaration? FindLoadScriptFunction(List<Statement> statements)
    {
        foreach (var stmt in statements)
        {
            if (
                stmt is FunctionDeclaration func
                && func.Id?.Name.Equals("loadScript", StringComparison.OrdinalIgnoreCase) == true
            )
            {
                return func;
            }
        }
        return null;
    }

    private static InlineAnalysis AnalyzeLoadScriptFunction(
        FunctionDeclaration loadScriptFunc,
        List<Statement> allStatements
    )
    {
        // The template permits other boilerplate alongside the function.
        if (allStatements.Exists(statement => statement != loadScriptFunc && !IsBoilerplateStatement(statement)))
            return new InlineAnalysis(InlineClassification.CustomOutsideLoadScript);

        var funcBody = loadScriptFunc.Body.Body.ToList();
        var windowAssignments = WindowAssignments(funcBody).ToArray();

        // Must have window.org and window.app
        var hasOrg = windowAssignments.Contains("org", StringComparer.Ordinal);
        var hasApp = windowAssignments.Contains("app", StringComparer.Ordinal);

        if (!hasOrg || !hasApp)
        {
            return new InlineAnalysis(InlineClassification.MissingAppIdentity);
        }

        // Check for unrecognized window.* assignments
        if (windowAssignments.Any(name => !KnownWindowProperties.Contains(name)))
        {
            return new InlineAnalysis(InlineClassification.UnknownLoadScriptAssignments);
        }

        // Check if all statements in the function body are boilerplate
        if (funcBody.Exists(statement => !IsBoilerplateStatement(statement)))
        {
            return new InlineAnalysis(InlineClassification.CustomLoadScript);
        }

        return new InlineAnalysis(InlineClassification.LoadScriptDefinition);
    }

    private static InlineAnalysis AnalyzeInlineInitScript(string scriptContent, List<Statement> statements)
    {
        // First check: if ALL statements are boilerplate, it's standard (safe to delete)
        // This handles standalone scripts like just "window.featureToggles = {...}"
        if (statements.All(IsBoilerplateStatement))
        {
            return new InlineAnalysis(InlineClassification.TemplateStatements);
        }

        // Extract custom content (strip boilerplate like loadScript() calls)
        var cleanedContent = ExtractCustomContent(scriptContent, statements);

        // Script has non-boilerplate content - check for unrecognized window.* assignments
        var windowAssignments = WindowAssignments(statements);

        if (windowAssignments.Any(name => !KnownWindowProperties.Contains(name)))
        {
            return new InlineAnalysis(InlineClassification.UnknownWindowAssignments, cleanedContent);
        }

        // If cleaned content is empty, all was boilerplate (shouldn't happen due to earlier check)
        if (string.IsNullOrWhiteSpace(cleanedContent))
        {
            return new InlineAnalysis(InlineClassification.TemplateStatements);
        }

        return new InlineAnalysis(InlineClassification.CustomScript, cleanedContent);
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

    private static bool IsAllowedStatement(Statement stmt)
    {
        // Allow empty statements (e.g., from double semicolons ;;)
        if (stmt is EmptyStatement)
            return true;

        // Allow var appId = ... declarations
        if (stmt is VariableDeclaration varDecl)
        {
            return varDecl.Declarations.Any(d => d.Id is Identifier id && id.Name == "appId");
        }

        return false;
    }

    /// <summary>
    /// Known window properties that are boilerplate from the standard template.
    /// </summary>
    private static readonly HashSet<string> KnownWindowProperties = new(StringComparer.Ordinal)
    {
        "org",
        "app",
        "reportee",
        "featureToggles",
    };

    /// <summary>
    /// Determines if a statement is boilerplate that should be stripped from extracted scripts.
    /// </summary>
    private static bool IsBoilerplateStatement(Statement stmt)
    {
        if (WindowProperty(stmt) is { } property)
            return KnownWindowProperties.Contains(property);

        // loadScript() call is boilerplate
        if (
            stmt is ExpressionStatement callStmt
            && callStmt.Expression is CallExpression call
            && call.Callee is Identifier calleeId
            && calleeId.Name.Equals("loadScript", StringComparison.OrdinalIgnoreCase)
        )
        {
            return true;
        }

        // Reuse IsAllowedStatement for appId declarations and empty statements
        return IsAllowedStatement(stmt);
    }

    /// <summary>
    /// Extracts only the custom (non-boilerplate) content from a script.
    /// </summary>
    private static string? ExtractCustomContent(string source, List<Statement> statements)
    {
        var customStatements = statements.Where(s => !IsBoilerplateStatement(s)).ToList();

        if (customStatements.Count == 0)
            return null;

        // Extract each statement's original text and join
        var parts = customStatements.Select(s => source.Substring(s.Range.Start, s.Range.End - s.Range.Start)).ToList();

        return string.Join("\n\n", parts).Trim();
    }

    private static bool IsLoadScriptCallOnly(string normalized)
    {
        return normalized.Equals("loadScript();", StringComparison.OrdinalIgnoreCase)
            || normalized.Equals("loadScript()", StringComparison.OrdinalIgnoreCase);
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespacePattern();
}
