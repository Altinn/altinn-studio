namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9.RuleFunctions;

/// <summary>Human-readable descriptions of why a data processing rule could not be converted to C#.</summary>
internal static class ProcessorComments
{
    internal static string ManualConversion(ProcessorProblem problem) =>
        problem switch
        {
            ProcessorProblem.Unsupported unsupported => UnsupportedRule(unsupported),
            ProcessorProblem.ToolError error => error.Diagnostic,
            _ => throw new ArgumentOutOfRangeException(nameof(problem)),
        };

    private static string UnsupportedRule(ProcessorProblem.Unsupported problem) =>
        problem.Issue switch
        {
            ProcessorIssue.NoInputs => "No mapped inputs; the legacy frontend did not execute this rule.",
            ProcessorIssue.OutputCount => "Expected one mapped output.",
            ProcessorIssue.RepeatedOutput => $"Output '{problem.Symbol}' is inside a repeating group.",
            ProcessorIssue.MissingHandler => "Handler function is missing or could not be parsed.",
            ProcessorIssue.RowContext => $"Model path '{problem.Symbol}' requires a repeating-row context.",
            ProcessorIssue.UnresolvedPath => $"Model path '{problem.Symbol}' could not be resolved.",
            ProcessorIssue.FunctionShape => "Expected a function with one input object and a block body.",
            ProcessorIssue.ModelType => $"Model type '{problem.Symbol}' has no plain C# translation.",
            ProcessorIssue.LocalDeclaration => "Destructuring and local functions need manual conversion.",
            ProcessorIssue.Statement => $"Statement {problem.Symbol} needs manual conversion.",
            ProcessorIssue.AssignmentTarget => "Assignment target needs manual conversion.",
            ProcessorIssue.AssignmentOperator => $"Assignment operator {problem.Symbol} needs manual conversion.",
            ProcessorIssue.NullableLocal => "Assigning null or undefined to a local needs manual conversion.",
            ProcessorIssue.IncompatibleLocal => "A local changes between incompatible types.",
            ProcessorIssue.UnaryOperator => "Unsupported unary operator.",
            ProcessorIssue.Expression => $"Expression {problem.Symbol} needs manual conversion.",
            ProcessorIssue.NonTextLength => "length of a non-text value.",
            ProcessorIssue.NullableValue => "A value is sometimes null.",
            ProcessorIssue.Operator => $"Operator {problem.Symbol} needs manual conversion.",
            ProcessorIssue.NumberOutOfRange => "Numeric literal is outside the range of a C# decimal.",
            ProcessorIssue.NumericList => "A list is used as a number.",
            ProcessorIssue.CallArguments => "Calls with several arguments need manual conversion.",
            ProcessorIssue.MathMethod => $"Math.{problem.Symbol} needs manual conversion.",
            ProcessorIssue.FunctionCall => "Function call needs manual conversion.",
            ProcessorIssue.Method => $"Method {problem.Symbol} needs manual conversion.",
            ProcessorIssue.Every => "every needs manual conversion.",
            ProcessorIssue.ForEach => "forEach needs manual conversion.",
            ProcessorIssue.ForEachReturn => "return inside forEach needs manual conversion.",
            _ => throw new ArgumentOutOfRangeException(nameof(problem)),
        };
}
