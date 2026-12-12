namespace Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration.CalculationExpressions;

/// <summary>Why a JavaScript rule could not be represented as a model expression.</summary>
internal abstract record CalculationProblem
{
    private CalculationProblem() { }

    internal sealed record Unsupported(CalculationIssue Issue, string? Symbol = null) : CalculationProblem;

    internal sealed record MissingSchema(string Path) : CalculationProblem;

    internal sealed record ToolError(string Diagnostic) : CalculationProblem;
}

/// <summary>Unwinds a nested expression conversion without retaining a partial result.</summary>
internal sealed class CalculationRejectedException(CalculationIssue issue, string? symbol = null)
    : NotSupportedException
{
    internal CalculationProblem.Unsupported Problem { get; } = new(issue, symbol);
}

internal enum CalculationIssue
{
    AssignmentTarget,
    UnassignedCompound,
    CompoundOperator,
    StringAddition,
    NumericValue,
    DynamicInput,
    UnconfiguredInput,
    NumericArguments,
    UnprovenNumber,
    Call,
    Rounding,
    MembershipType,
    MissingMember,
    Method,
    HelperCall,
    HelperParameter,
    HelperEffects,
    HelperBody,
    TemplateLiteral,
    TemplateValue,
    ReservedTemplate,
    PossibleReservedTemplate,
    CheckboxGuard,
    CheckboxBlock,
    CheckboxDeclaration,
    CheckboxAccumulator,
    MissingCheckboxAccumulator,
    EmptyCheckboxOptions,
    CheckboxPredicate,
    EmptySelectionValue,
    CheckboxInputType,
    CheckboxBoolean,
    CheckboxParameter,
    CheckboxDomain,
    CheckboxContribution,
    EmptySelectionContribution,
    CheckboxBranchInput,
    FunctionBody,
    AsyncFunction,
    InputType,
    OutputConversion,
    ExpressionComplexity,
    LocalDeclaration,
    DuplicateHelper,
    Statement,
    NonFiniteNumber,
    Literal,
    UnknownVariable,
    LogicalOperator,
    UnaryOperator,
    Expression,
    UninitializedLocal,
    StringCoercion,
    StrictUndefined,
    EqualityCoercion,
    ReservedConcatenation,
    StringOrdering,
    Operator,
    ZeroDenominator,
    NumericCoercion,
    Truthiness,
    BlockDeclaration,
    ConditionalHelper,
    ConditionalSelection,
    BranchTypes,
    ExpansionLimit,
    InvalidModel,
    OutputCount,
    RepeatingScalar,
    OutputType,
    RowScope,
    NoInputs,
    MissingFunction,
    ExpressionSize,
    RowPlaceholder,
    DepthLimit,
    SelfReference,
    OverlappingTargets,
    SharedSnapshot,
    ConfigurationUnreadable,
    ExistingProcessor,
    ProcessorConflict,
    ExpressionConflict,
    ConnectedFallback,
}

internal sealed record CalculationFallback(
    string LayoutSet,
    string RuleId,
    string? Function,
    CalculationProblem Problem,
    bool RequiresManualWork
) : UpgradeDetail;
