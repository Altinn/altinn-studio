using Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration;

namespace Altinn.Studio.StudioctlServer.Studioctl;

internal static partial class UpgradePresentation
{
    private static string ConditionalFailureText(ConditionalFailure failure) =>
        failure switch
        {
            ConditionalFailure.Syntax syntax =>
                $"Could not lower conditional function: {ConditionalSyntaxText(syntax)}",
            ConditionalFailure.ParserError error => $"Could not lower conditional function: {error.Diagnostic}",
            ConditionalFailure.Expression expression => ConditionalExpressionText(expression),
            _ => throw new ArgumentOutOfRangeException(nameof(failure)),
        };

    private static string ConditionalSyntaxText(ConditionalFailure.Syntax failure) =>
        failure.Issue switch
        {
            ConditionalSyntaxIssue.FunctionCount => "Expected one function",
            ConditionalSyntaxIssue.FunctionKind => "Expected a synchronous, non-generator function",
            ConditionalSyntaxIssue.ParameterShape => "Only one plain object parameter is supported",
            ConditionalSyntaxIssue.UndefinedParameter => "A parameter shadowing undefined requires manual conversion",
            ConditionalSyntaxIssue.FunctionBody => "Unsupported function body",
            ConditionalSyntaxIssue.ExpressionSubstitution => "Could not substitute expression",
            ConditionalSyntaxIssue.ControlFlowLimit => "Conditional rule has too many control-flow paths",
            ConditionalSyntaxIssue.Destructuring => "Only plain object destructuring is supported",
            ConditionalSyntaxIssue.Declaration => "Unsupported variable declaration",
            ConditionalSyntaxIssue.CompoundAssignment => "Compound assignments in conditional rules are not supported",
            ConditionalSyntaxIssue.InvalidAssignmentTarget =>
                "Conditional rules cannot assign to global variables or replace their object parameter",
            ConditionalSyntaxIssue.Statement => $"Unsupported conditional-rule statement: {failure.Symbol}",
            ConditionalSyntaxIssue.ExpansionLimit => "Expanded conditional expression exceeds the size limit",
            ConditionalSyntaxIssue.BlockScopedVariables => "Block-scoped conditional locals require manual conversion",
            ConditionalSyntaxIssue.VariableBinding => "Unsupported variable binding",
            ConditionalSyntaxIssue.RepeatedDeclaration =>
                "Shadowed or repeated variable declarations require manual conversion",
            ConditionalSyntaxIssue.ReadBeforeAssignment => $"Variable '{failure.Symbol}' is read before assignment",
            ConditionalSyntaxIssue.MemberSubstitution => "Could not substitute member object",
            ConditionalSyntaxIssue.ComputedPropertySubstitution => "Could not substitute computed property",
            ConditionalSyntaxIssue.ImpureCall => "Only pure string searches and conditional helper calls are supported",
            ConditionalSyntaxIssue.HelperAfterMutation =>
                "A helper called after changing its input object requires manual conversion",
            ConditionalSyntaxIssue.CallSubstitution => "Could not substitute call expression",
            ConditionalSyntaxIssue.AssignmentExpression => "Assignments inside expressions are not supported",
            ConditionalSyntaxIssue.UpdateExpression => "Updates and delete inside expressions are not supported",
            ConditionalSyntaxIssue.UnarySubstitution => "Could not substitute unary expression",
            ConditionalSyntaxIssue.ObjectConstruction => "Object construction is not supported",
            ConditionalSyntaxIssue.Sequence => "Sequence expressions are not supported",
            ConditionalSyntaxIssue.LocalFunction => "Local functions are not supported in conditional rules",
            _ => throw new ArgumentOutOfRangeException(nameof(failure)),
        };

    private static string ConditionalExpressionText(ConditionalFailure.Expression failure) =>
        failure.Issue switch
        {
            ConditionalExpressionIssue.ArithmeticOperator =>
                $"Unsupported conditional arithmetic operator: {failure.Symbol}",
            ConditionalExpressionIssue.RelationalOperands =>
                "Relational comparisons require numeric operands; JavaScript string ordering is different",
            ConditionalExpressionIssue.ArithmeticInputs => "Arithmetic requires numeric model inputs",
            ConditionalExpressionIssue.ZeroDenominator => "Division is not guarded against a zero denominator",
            ConditionalExpressionIssue.ReservedNullString =>
                "Unrestricted strings may contain the reserved expression value 'null'",
            ConditionalExpressionIssue.ObjectComparison => "Object-to-primitive comparisons require manual conversion",
            ConditionalExpressionIssue.StrictNullComparison =>
                "Unrestricted strings cannot preserve a strict null comparison",
            ConditionalExpressionIssue.NumericString =>
                "Radix-prefixed and non-finite numeric strings require JavaScript-specific numeric coercion",
            ConditionalExpressionIssue.EqualityTypes =>
                "Cannot preserve JavaScript equality without compatible model types or bounded string values",
            ConditionalExpressionIssue.NormalizedNullString =>
                "The dataModel expression normalizes the exact string 'null' to null before comparison",
            ConditionalExpressionIssue.IndexOffset => "indexOf with a starting position requires manual conversion",
            ConditionalExpressionIssue.SearchText =>
                "String search text must preserve its type and reserved-value casing",
            ConditionalExpressionIssue.CallShape =>
                "Only includes with one argument and pure conditional helper calls are supported",
            ConditionalExpressionIssue.SearchDomain =>
                "String searches require a bounded string domain to preserve reserved text values",
            ConditionalExpressionIssue.HelperMissing => $"Conditional function '{failure.Symbol}' was not found",
            ConditionalExpressionIssue.HelperArgument =>
                "Conditional helpers must receive the current input object unchanged",
            ConditionalExpressionIssue.RecursiveHelper =>
                $"Recursive conditional helper '{failure.Symbol}' requires manual conversion",
            ConditionalExpressionIssue.HelperParse => "Conditional helper could not be parsed",
            ConditionalExpressionIssue.HelperMutation =>
                "Conditional helpers that mutate their input object are not pure",
            ConditionalExpressionIssue.HelperInitializer => "Conditional helper initializer could not be converted",
            ConditionalExpressionIssue.HelperReturn => "Conditional helper could not be converted",
            ConditionalExpressionIssue.ExpansionLimit =>
                "Expanded conditional expression exceeds the conversion size limit",
            ConditionalExpressionIssue.Truthiness =>
                "Cannot preserve JavaScript truthiness for an untyped value or an unrestricted string",
            ConditionalExpressionIssue.Expression => $"Unsupported conditional expression: {failure.Symbol}",
            ConditionalExpressionIssue.NonStringLength => "Only string length has a matching expression operation",
            ConditionalExpressionIssue.LengthDomain =>
                "String length requires a bounded domain because reserved text values are normalized",
            ConditionalExpressionIssue.LengthTarget => "❌ Failed to convert target of .length access",
            ConditionalExpressionIssue.PropertyAccess => $"❌ Could not resolve property access: {failure.Symbol}",
            ConditionalExpressionIssue.TypeOfComparison => "Only equality comparisons of typeof results are supported",
            ConditionalExpressionIssue.TypeOfLiteral => "Expected a literal type name in a typeof comparison",
            ConditionalExpressionIssue.TypeOfOperand => "The typeof operand could not be resolved",
            ConditionalExpressionIssue.TypeOfString =>
                "An unrestricted string can contain the reserved expression value 'null'",
            ConditionalExpressionIssue.NegationArgument => "❌ Failed to convert argument of unary - expression",
            ConditionalExpressionIssue.NegationType => "⚠️ Unary minus applied to non-numeric value",
            ConditionalExpressionIssue.NumericCoercion =>
                "Unary numeric coercion requires a present numeric input so undefined does not become zero",
            ConditionalExpressionIssue.ReturnExpression => "Could not convert return expression to expression language",
            ConditionalExpressionIssue.JsonDepth => "Expanded conditional expression exceeds the JSON depth limit",
            ConditionalExpressionIssue.FunctionMissing => $"Function '{failure.Symbol}' not found in RuleHandler.js",
            _ => throw new ArgumentOutOfRangeException(nameof(failure)),
        };
}
