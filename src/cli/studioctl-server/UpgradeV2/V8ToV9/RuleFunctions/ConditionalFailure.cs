namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9.RuleFunctions;

/// <summary>The first problem that makes an automatic translation of a conditional rule unsafe.</summary>
internal abstract record ConditionalFailure
{
    private ConditionalFailure() { }

    internal abstract string Message { get; }

    internal sealed record Syntax(ConditionalSyntaxIssue Issue, string? Symbol = null) : ConditionalFailure
    {
        internal override string Message => DescribeSyntax(Issue, Symbol);

        private static string DescribeSyntax(ConditionalSyntaxIssue issue, string? symbol) =>
            issue switch
            {
                ConditionalSyntaxIssue.FunctionCount => "Expected one function",
                ConditionalSyntaxIssue.FunctionKind => "Expected a synchronous, non-generator function",
                ConditionalSyntaxIssue.ParameterShape => "Only one plain object parameter is supported",
                ConditionalSyntaxIssue.UndefinedParameter =>
                    "A parameter shadowing undefined requires manual conversion",
                ConditionalSyntaxIssue.FunctionBody => "Unsupported function body",
                ConditionalSyntaxIssue.ExpressionSubstitution => "Could not substitute expression",
                ConditionalSyntaxIssue.ControlFlowLimit => "Conditional rule has too many control-flow paths",
                ConditionalSyntaxIssue.Destructuring => "Only plain object destructuring is supported",
                ConditionalSyntaxIssue.Declaration => "Unsupported variable declaration",
                ConditionalSyntaxIssue.CompoundAssignment =>
                    "Compound assignments in conditional rules are not supported",
                ConditionalSyntaxIssue.InvalidAssignmentTarget =>
                    "Conditional rules cannot assign to global variables or replace their object parameter",
                ConditionalSyntaxIssue.Statement => $"Unsupported conditional-rule statement: {symbol}",
                ConditionalSyntaxIssue.ExpansionLimit => "Expanded conditional expression exceeds the size limit",
                ConditionalSyntaxIssue.BlockScopedVariables =>
                    "Block-scoped conditional locals require manual conversion",
                ConditionalSyntaxIssue.VariableBinding => "Unsupported variable binding",
                ConditionalSyntaxIssue.RepeatedDeclaration =>
                    "Shadowed or repeated variable declarations require manual conversion",
                ConditionalSyntaxIssue.ReadBeforeAssignment => $"Variable '{symbol}' is read before assignment",
                ConditionalSyntaxIssue.MemberSubstitution => "Could not substitute member object",
                ConditionalSyntaxIssue.ComputedPropertySubstitution => "Could not substitute computed property",
                ConditionalSyntaxIssue.ImpureCall =>
                    "Only pure string searches and conditional helper calls are supported",
                ConditionalSyntaxIssue.HelperAfterMutation =>
                    "A helper called after changing its input object requires manual conversion",
                ConditionalSyntaxIssue.CallSubstitution => "Could not substitute call expression",
                ConditionalSyntaxIssue.AssignmentExpression => "Assignments inside expressions are not supported",
                ConditionalSyntaxIssue.UpdateExpression => "Updates and delete inside expressions are not supported",
                ConditionalSyntaxIssue.UnarySubstitution => "Could not substitute unary expression",
                ConditionalSyntaxIssue.ObjectConstruction => "Object construction is not supported",
                ConditionalSyntaxIssue.Sequence => "Sequence expressions are not supported",
                ConditionalSyntaxIssue.LocalFunction => "Local functions are not supported in conditional rules",
                _ => throw new ArgumentOutOfRangeException(nameof(issue)),
            };
    }

    internal sealed record ParserError(string Diagnostic) : ConditionalFailure
    {
        internal override string Message => Diagnostic;
    }

    internal sealed record Expression(ConditionalExpressionIssue Issue, string? Symbol = null) : ConditionalFailure
    {
        internal override string Message => DescribeExpression(Issue, Symbol);

        private static string DescribeExpression(ConditionalExpressionIssue issue, string? symbol) =>
            issue switch
            {
                ConditionalExpressionIssue.UnknownFieldType => $"Cannot resolve the type of '{symbol}'",
                ConditionalExpressionIssue.ArithmeticOperator =>
                    $"Unsupported conditional arithmetic operator: {symbol}",
                ConditionalExpressionIssue.RelationalOperands =>
                    "Relational comparisons require numeric operands; JavaScript string ordering is different",
                ConditionalExpressionIssue.ArithmeticInputs => "Arithmetic requires numeric model inputs",
                ConditionalExpressionIssue.ZeroDenominator => "Division is not guarded against a zero denominator",
                ConditionalExpressionIssue.ReservedNullString =>
                    "Unrestricted strings may contain the reserved expression value 'null'",
                ConditionalExpressionIssue.ObjectComparison =>
                    "Object-to-primitive comparisons require manual conversion",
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
                ConditionalExpressionIssue.HelperMissing => $"Conditional function '{symbol}' was not found",
                ConditionalExpressionIssue.HelperArgument =>
                    "Conditional helpers must receive the current input object unchanged",
                ConditionalExpressionIssue.RecursiveHelper =>
                    $"Recursive conditional helper '{symbol}' requires manual conversion",
                ConditionalExpressionIssue.HelperParse => "Conditional helper could not be parsed",
                ConditionalExpressionIssue.HelperMutation =>
                    "Conditional helpers that mutate their input object are not pure",
                ConditionalExpressionIssue.HelperInitializer => "Conditional helper initializer could not be converted",
                ConditionalExpressionIssue.HelperReturn => "Conditional helper could not be converted",
                ConditionalExpressionIssue.ExpansionLimit =>
                    "Expanded conditional expression exceeds the conversion size limit",
                ConditionalExpressionIssue.Truthiness =>
                    "Cannot preserve JavaScript truthiness for an untyped value or an unrestricted string",
                ConditionalExpressionIssue.Expression => $"Unsupported conditional expression: {symbol}",
                ConditionalExpressionIssue.NonStringLength => "Only string length has a matching expression operation",
                ConditionalExpressionIssue.LengthDomain =>
                    "String length requires a bounded domain because reserved text values are normalized",
                ConditionalExpressionIssue.LengthTarget => "Failed to convert target of .length access",
                ConditionalExpressionIssue.PropertyAccess => $"Could not resolve property access: {symbol}",
                ConditionalExpressionIssue.TypeOfComparison =>
                    "Only equality comparisons of typeof results are supported",
                ConditionalExpressionIssue.TypeOfLiteral => "Expected a literal type name in a typeof comparison",
                ConditionalExpressionIssue.TypeOfOperand => "The typeof operand could not be resolved",
                ConditionalExpressionIssue.TypeOfString =>
                    "An unrestricted string can contain the reserved expression value 'null'",
                ConditionalExpressionIssue.NegationArgument => "Failed to convert argument of unary - expression",
                ConditionalExpressionIssue.NegationType => "Unary minus applied to non-numeric value",
                ConditionalExpressionIssue.NumericCoercion =>
                    "Unary numeric coercion requires a present numeric input so undefined does not become zero",
                ConditionalExpressionIssue.ReturnExpression =>
                    "Could not convert return expression to expression language",
                ConditionalExpressionIssue.JsonDepth => "Expanded conditional expression exceeds the JSON depth limit",
                ConditionalExpressionIssue.FunctionMissing => $"Function '{symbol}' not found in RuleHandler.js",
                _ => throw new ArgumentOutOfRangeException(nameof(issue)),
            };
    }
}

internal enum ConditionalSyntaxIssue
{
    FunctionCount,
    FunctionKind,
    ParameterShape,
    UndefinedParameter,
    FunctionBody,
    ExpressionSubstitution,
    ControlFlowLimit,
    Destructuring,
    Declaration,
    CompoundAssignment,
    InvalidAssignmentTarget,
    Statement,
    ExpansionLimit,
    BlockScopedVariables,
    VariableBinding,
    RepeatedDeclaration,
    ReadBeforeAssignment,
    MemberSubstitution,
    ComputedPropertySubstitution,
    ImpureCall,
    HelperAfterMutation,
    CallSubstitution,
    AssignmentExpression,
    UpdateExpression,
    UnarySubstitution,
    ObjectConstruction,
    Sequence,
    LocalFunction,
}

internal enum ConditionalExpressionIssue
{
    UnknownFieldType,
    ArithmeticOperator,
    RelationalOperands,
    ArithmeticInputs,
    ZeroDenominator,
    ReservedNullString,
    ObjectComparison,
    StrictNullComparison,
    NumericString,
    EqualityTypes,
    NormalizedNullString,
    IndexOffset,
    SearchText,
    CallShape,
    SearchDomain,
    HelperMissing,
    HelperArgument,
    RecursiveHelper,
    HelperParse,
    HelperMutation,
    HelperInitializer,
    HelperReturn,
    ExpansionLimit,
    Truthiness,
    Expression,
    NonStringLength,
    LengthDomain,
    LengthTarget,
    PropertyAccess,
    TypeOfComparison,
    TypeOfLiteral,
    TypeOfOperand,
    TypeOfString,
    NegationArgument,
    NegationType,
    NumericCoercion,
    ReturnExpression,
    JsonDepth,
    FunctionMissing,
}
