namespace Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration;

/// <summary>The first problem that makes an automatic translation of a conditional rule unsafe.</summary>
internal abstract record ConditionalFailure
{
    private ConditionalFailure() { }

    internal sealed record Syntax(ConditionalSyntaxIssue Issue, string? Symbol = null) : ConditionalFailure;

    internal sealed record ParserError(string Diagnostic) : ConditionalFailure;

    internal sealed record Expression(ConditionalExpressionIssue Issue, string? Symbol = null) : ConditionalFailure;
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
