using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9.RuleFunctions;

/// <summary>The expression a conditional rule is converted to, or the first reason it cannot be.</summary>
internal sealed record Conversion(FormsExpression? Hidden, ConditionalFailure? Failure);

/// <summary>
/// Converts the function of a conditional rule to the expression of when its components are hidden. A conversion
/// gives the same answer as the function for every value the inputs can have, or none.
/// </summary>
internal sealed class ExpressionConverter(RuleHandler handler)
{
    // A layout page is read 64 levels deep, and hidden is four levels into it.
    private const int MaxDepth = 60;

    // Numeric comparisons coerce operands without depending on either runtime's number formatting. Both comparisons
    // return false for null, so a missing input is not equal to zero.
    internal static object[] NumericEquals(object? left, object? right) =>
        ["and", new object?[] { "greaterThanEq", left, right }, new object?[] { "lessThanEq", left, right }];

    // More specific matchers come first.
    private static readonly IExpressionMatcher[] _matchers =
    [
        new ParenthesizedExpressionMatcher(),
        new ConditionalExpressionMatcher(),
        // Before the comparisons, which would take window.location.host for an input.
        new WindowLocationMatcher(),
        // Before the comparisons, which would compare typeof as a text.
        new TypeofMatcher(),
        new CallExpressionMatcher(),
        // Before the property access, which would take length for an input.
        new LengthCheckMatcher(),
        new UnaryPlusMatcher(),
        new LiteralMatcher(),
        new PropertyAccessMatcher(),
        new IdentifierMatcher(),
        new BinaryComparisonMatcher(),
        new LogicalOperatorMatcher(),
    ];

    /// <param name="function">The function the rule calls.</param>
    /// <param name="inputs">The field of the data model each name of the function's object is, as the rule writes it.</param>
    /// <param name="shows">Whether the rule shows its components when the function returns true.</param>
    /// <param name="types">Whether the field of a name is a <c>string</c>, a <c>number</c> or a <c>boolean</c>, where that is known.</param>
    /// <param name="options">The only texts the field of a name can have, where that is known.</param>
    public Conversion Convert(
        ConditionalFunction function,
        IReadOnlyList<(string Name, string Field)> inputs,
        bool shows,
        IReadOnlyDictionary<string, string> types,
        IReadOnlyDictionary<string, IReadOnlyList<string>> options
    )
    {
        var parsed = new JavaScriptExpressionParser().ParseFunction(function.Implementation);
        if (!parsed.Success || parsed.ReturnExpression is not { } returned)
            return Failed(
                parsed.Failure ?? new ConditionalFailure.Expression(ConditionalExpressionIssue.ReturnExpression)
            );

        var context = new ConversionContext
        {
            InputParams = inputs.ToDictionary(
                input => input.Name,
                input => RulePaths.WithoutRowPlaceholders(input.Field),
                StringComparer.Ordinal
            ),
            ObjectParameterName = parsed.ObjectParameterName,
            Matchers = [.. _matchers],
            GlobalConstants = handler.Constants,
            InputTypes = types,
            InputOptions = options,
            FunctionDefinitions = handler.Functions,
        };

        // Initializers are converted even when the return does not use their value. Dropping an unsupported call
        // there could hide what it does.
        var unsupported = parsed.EvaluatedExpressions.Any(evaluated =>
            !context.IsPureValue(evaluated) && context.ConvertExpression(evaluated) == null
        );
        var converted = unsupported ? null : context.ConvertBoolean(returned);
        if (converted is null)
            return Failed(
                context.Failure ?? new ConditionalFailure.Expression(ConditionalExpressionIssue.ReturnExpression)
            );
        if (shows)
            converted = new object[] { "not", converted };

        var expression = Expression(converted);
        if (expression is null)
            return Failed(new ConditionalFailure.Expression(ConditionalExpressionIssue.ReturnExpression));
        expression = ExpressionSimplifier.Simplify(expression);
        return expression.Depth > MaxDepth
            ? Failed(new ConditionalFailure.Expression(ConditionalExpressionIssue.JsonDepth))
            : new Conversion(expression, null);
    }

    private static Conversion Failed(ConditionalFailure failure) => new(null, failure);

    // The matchers build an expression as lists that start with the name of the function, and the values of
    // JavaScript.
    private static FormsExpression? Expression(object? value) =>
        value switch
        {
            null => FormsExpression.Null.Value,
            string text => new FormsExpression.Text(text),
            bool boolean => new FormsExpression.Bool(boolean),
            int or long or float or double or decimal => new FormsExpression.Number(
                System.Convert.ToDouble(value, System.Globalization.CultureInfo.InvariantCulture)
            ),
            object?[] { Length: > 0 } list when list[0] is string function => Call(function, list[1..]),
            _ => null,
        };

    private static FormsExpression? Call(string function, object?[] arguments)
    {
        var converted = new FormsExpression[arguments.Length];
        for (var index = 0; index < arguments.Length; index++)
        {
            if (Expression(arguments[index]) is not { } argument)
                return null;
            converted[index] = argument;
        }
        return new FormsExpression.FunctionCall(function, [.. converted]);
    }
}
