using Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration.CalculationExpressions;

namespace Altinn.Studio.StudioctlServer.Studioctl;

internal static partial class UpgradePresentation
{
    private static string CalculationProblemText(CalculationProblem problem) =>
        problem switch
        {
            CalculationProblem.Unsupported rejected => UnsupportedCalculationText(rejected),
            CalculationProblem.ToolError error => error.Diagnostic,
            CalculationProblem.MissingSchema schema =>
                $"Nullable calculation output could not be resolved in the model schema '{CheckoutFile(null, schema.Path)}'.",
            _ => throw new ArgumentOutOfRangeException(nameof(problem)),
        };

    private static string UnsupportedCalculationText(CalculationProblem.Unsupported problem) =>
        problem.Issue switch
        {
            CalculationIssue.AssignmentTarget => "Assignment changes an unsupported target or constant.",
            CalculationIssue.UnassignedCompound => "Compound assignment reads a value before it is assigned.",
            CalculationIssue.CompoundOperator => "Unsupported compound assignment.",
            CalculationIssue.StringAddition => "String addition concatenates values instead of adding numbers.",
            CalculationIssue.NumericValue => "Expected a numeric value or null.",
            CalculationIssue.DynamicInput => "Computed input name is not a finite known field.",
            CalculationIssue.UnconfiguredInput => $"Computed calculation input '{problem.Symbol}' is not configured.",
            CalculationIssue.NumericArguments => "Unsupported numeric conversion arguments.",
            CalculationIssue.UnprovenNumber => "Numeric conversion requires a proven finite numeric input.",
            CalculationIssue.Call => "Unsupported calculation call.",
            CalculationIssue.Rounding =>
                "Rounding requires C# conversion: the frontend and backend round function disagree at ties.",
            CalculationIssue.MembershipType => "String membership requires a known string argument.",
            CalculationIssue.MissingMember => "String membership can execute on a missing input.",
            CalculationIssue.Method => $"Method '{problem.Symbol}' requires C# conversion.",
            CalculationIssue.HelperCall => "Recursive, asynchronous, or mismatched helper call.",
            CalculationIssue.HelperParameter => "Unsupported helper parameter.",
            CalculationIssue.HelperEffects => "Helper has side effects or unsupported statements.",
            CalculationIssue.HelperBody => "Unsupported helper body.",
            CalculationIssue.TemplateLiteral => "Invalid template literal.",
            CalculationIssue.TemplateValue => "Template requires string conversion of a missing or unsupported value.",
            CalculationIssue.ReservedTemplate => "Template produces a reserved expression string.",
            CalculationIssue.PossibleReservedTemplate => "Template may produce a reserved expression string.",
            CalculationIssue.CheckboxGuard =>
                "Checkbox splitting requires a finite selection and a guard against null.",
            CalculationIssue.CheckboxBlock => "Checkbox iteration requires a block callback.",
            CalculationIssue.CheckboxDeclaration => "Unsupported checkbox callback declaration.",
            CalculationIssue.CheckboxAccumulator => "Checkbox callbacks require one numeric accumulator addition.",
            CalculationIssue.MissingCheckboxAccumulator => "Checkbox callback has no numeric accumulator addition.",
            CalculationIssue.EmptyCheckboxOptions => "Checkbox options are empty.",
            CalculationIssue.CheckboxPredicate => "Checkbox completeness requires an expression callback.",
            CalculationIssue.EmptySelectionValue => "Empty checkbox selection does not resolve to a missing input.",
            CalculationIssue.CheckboxInputType => "Checkbox completeness requires numeric mapped inputs.",
            CalculationIssue.CheckboxBoolean => "Checkbox completeness callback must return a boolean.",
            CalculationIssue.CheckboxParameter => "Checkbox callbacks require one unshadowed option parameter.",
            CalculationIssue.CheckboxDomain => "Checkbox selections require a known finite option list.",
            CalculationIssue.CheckboxContribution =>
                "Checkbox additions require a mapped numeric input with a zero default.",
            CalculationIssue.EmptySelectionContribution =>
                "Empty checkbox selection does not resolve to a zero contribution.",
            CalculationIssue.CheckboxBranchInput =>
                "Checkbox additions require the same mapped numeric input in both branches.",
            CalculationIssue.FunctionBody => "Only block-bodied calculations are supported.",
            CalculationIssue.AsyncFunction =>
                "Async and generator functions do not return calculation values directly.",
            CalculationIssue.InputType => $"Input '{problem.Symbol}' has an unsupported or unresolved model type.",
            CalculationIssue.OutputConversion => "Result requires conversion to a different model value type.",
            CalculationIssue.ExpressionComplexity => "Calculation would produce an excessively large expression.",
            CalculationIssue.LocalDeclaration => "Destructured, shadowed, or repeated local declaration.",
            CalculationIssue.DuplicateHelper => "Repeated helper declaration.",
            CalculationIssue.Statement => $"Statement '{problem.Symbol}' requires C# conversion.",
            CalculationIssue.NonFiniteNumber => "Non-finite numeric literal.",
            CalculationIssue.Literal => "Unsupported literal.",
            CalculationIssue.UnknownVariable => "Unknown variable or member access.",
            CalculationIssue.LogicalOperator => "Unsupported logical operator.",
            CalculationIssue.UnaryOperator => "Unsupported unary operator.",
            CalculationIssue.Expression => $"Expression '{problem.Symbol}' requires C# conversion.",
            CalculationIssue.UninitializedLocal => "Local binding is read before initialization.",
            CalculationIssue.StringCoercion =>
                "String inputs require JS semantics for numeric coercion and reserved expression strings.",
            CalculationIssue.StrictUndefined => "Strict equality distinguishes a computed undefined from null.",
            CalculationIssue.EqualityCoercion => "Equality requires JS coercion or distinguishes missing values.",
            CalculationIssue.ReservedConcatenation => "Concatenation could produce a reserved expression string.",
            CalculationIssue.StringOrdering => "Comparing two strings requires lexicographic ordering.",
            CalculationIssue.Operator => $"Operator '{problem.Symbol}' requires C# conversion.",
            CalculationIssue.ZeroDenominator => "Division is not guarded against a zero denominator.",
            CalculationIssue.NumericCoercion => "Numeric coercion of strings or missing inputs requires C# conversion.",
            CalculationIssue.Truthiness => "Unsupported truthiness.",
            CalculationIssue.BlockDeclaration => "Nested block-scoped declarations require C# conversion.",
            CalculationIssue.ConditionalHelper => "Conditionally declared helpers require C# conversion.",
            CalculationIssue.ConditionalSelection =>
                "Block-local selection lists with early returns require C# conversion.",
            CalculationIssue.BranchTypes => "Branches return different JS value types.",
            CalculationIssue.ExpansionLimit => "Expanded calculation exceeds the size limit.",
            CalculationIssue.InvalidModel => "Data type is not a model file name.",
            CalculationIssue.OutputCount => "Expected one mapped output.",
            CalculationIssue.RepeatingScalar => "Repeating scalar collection outputs require C# conversion.",
            CalculationIssue.OutputType => "Output model type could not be resolved.",
            CalculationIssue.RowScope => "Input and output use different repeating row placeholders.",
            CalculationIssue.NoInputs => "No mapped inputs; the legacy frontend did not execute this rule.",
            CalculationIssue.MissingFunction => "JavaScript calculation function could not be resolved.",
            CalculationIssue.ExpressionSize => "Calculation expression exceeds the size limit.",
            CalculationIssue.RowPlaceholder => "Unsupported repeating row placeholders.",
            CalculationIssue.DepthLimit => "Calculation expression exceeds the configuration depth limit.",
            CalculationIssue.SelfReference => "Calculation reads its own output.",
            CalculationIssue.OverlappingTargets => "Multiple calculations write overlapping outputs.",
            CalculationIssue.SharedSnapshot =>
                "Connected calculations require the legacy input snapshot before any rule writes.",
            CalculationIssue.ConfigurationUnreadable => "Existing calculation configuration could not be read safely.",
            CalculationIssue.ExistingProcessor => "An existing generated C# processor already owns this layout set.",
            CalculationIssue.ProcessorConflict =>
                "An existing C# processor also writes this expression calculation's output.",
            CalculationIssue.ExpressionConflict =>
                "Calculation overlaps an existing expression calculation or its dependencies.",
            CalculationIssue.ConnectedFallback => "A connected calculation requires C# fallback.",
            _ => throw new ArgumentOutOfRangeException(nameof(problem)),
        };
}
