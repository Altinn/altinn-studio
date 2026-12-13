namespace Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration.DataProcessingRules;

/// <summary>Why a calculation needs a hand-written implementation in the generated processor.</summary>
internal abstract record ProcessorProblem
{
    private ProcessorProblem() { }

    internal sealed record Unsupported(ProcessorIssue Issue, string? Symbol = null) : ProcessorProblem;

    internal sealed record ToolError(string Diagnostic) : ProcessorProblem;
}

internal sealed class ProcessorRejectedException(ProcessorIssue issue, string? symbol = null) : NotSupportedException
{
    internal ProcessorProblem.Unsupported Problem { get; } = new(issue, symbol);
}

internal enum ProcessorIssue
{
    NoInputs,
    OutputCount,
    RepeatedOutput,
    MissingHandler,
    RowContext,
    UnresolvedPath,
    FunctionShape,
    ModelType,
    LocalDeclaration,
    Statement,
    AssignmentTarget,
    AssignmentOperator,
    NullableLocal,
    IncompatibleLocal,
    UnaryOperator,
    Expression,
    NonTextLength,
    NullableValue,
    Operator,
    NumericList,
    NumberOutOfRange,
    CallArguments,
    MathMethod,
    FunctionCall,
    Method,
    Every,
    ForEach,
    ForEachReturn,
}
