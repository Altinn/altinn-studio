using Acornima.Ast;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9.RuleFunctions;

internal partial class ConversionContext
{
    public ConditionalFailure? Failure { get; private set; }

    public object? Reject(ConditionalExpressionIssue issue, string? symbol = null) =>
        Reject(new ConditionalFailure.Expression(issue, symbol));

    public object? Reject(ConditionalFailure failure)
    {
        Failure ??= failure;
        return null;
    }

    /// <summary>
    /// Maps JavaScript parameter names (e.g., "value") to data model paths (e.g., "MyModel.Field.value")
    /// </summary>
    public Dictionary<string, string> InputParams { get; set; } = new();

    /// <summary>
    /// The name of the object parameter in the function (usually "obj")
    /// </summary>
    public string ObjectParameterName { get; set; } = "obj";

    /// <summary>
    /// Global constants extracted from the JavaScript file (e.g., var ShouldNotParticipate = 0;)
    /// Maps constant names to their literal values
    /// </summary>
    public IReadOnlyDictionary<string, object?> GlobalConstants { get; set; } = new Dictionary<string, object?>();

    public IReadOnlyDictionary<string, ConditionalFunction> FunctionDefinitions { get; set; } =
        new Dictionary<string, ConditionalFunction>();
    public HashSet<string> ActiveFunctions { get; set; } = new(StringComparer.Ordinal);
    internal ExpansionBudget Budget { get; set; } = new();
    internal Dictionary<string, ParseResult> ParsedFunctions { get; set; } = new(StringComparer.Ordinal);

    internal sealed class ExpansionBudget
    {
        public int Remaining { get; set; } = 8000;
    }

    public IReadOnlyDictionary<string, string> InputTypes { get; set; } = new Dictionary<string, string>();
    public IReadOnlyDictionary<string, IReadOnlyList<string>> InputOptions { get; set; } =
        new Dictionary<string, IReadOnlyList<string>>();

    // Validating an unused initializer must not require a denominator guard which is
    // established only on the path where its value is used. These reads cannot mutate state.
    public bool IsPureValue(Expression expression) =>
        expression switch
        {
            Literal => true,
            Identifier id => id.Name == ObjectParameterName || GlobalConstants.ContainsKey(id.Name),
            MemberExpression member => TryGetInputName(member, out _),
            BinaryExpression binary => IsPureValue(binary.Left) && IsPureValue(binary.Right),
            UnaryExpression unary when unary.Operator.ToString() is not "Delete" => IsPureValue(unary.Argument),
            ConditionalExpression choice => IsPureValue(choice.Test)
                && IsPureValue(choice.Consequent)
                && IsPureValue(choice.Alternate),
            _ => false,
        };

    public string? GetValueType(Expression expression) =>
        expression switch
        {
            Literal { Value: string } => "string",
            Literal { Value: bool } => "boolean",
            Literal { Value: int or long or double or float } => "number",
            Literal { Value: null } => "null",
            Identifier { Name: "undefined" } => "undefined",
            Identifier identifier when identifier.Name == ObjectParameterName => "object",
            Identifier identifier when GlobalConstants.TryGetValue(identifier.Name, out var value) => value switch
            {
                string => "string",
                bool => "boolean",
                int or long or double or float => "number",
                null => "null",
                _ => null,
            },
            MemberExpression member
                when TryGetInputName(member, out var name) && InputTypes.TryGetValue(name, out var type) => type,
            MemberExpression member when TryGetInputName(member, out var name) && !InputParams.ContainsKey(name) =>
                "undefined",
            MemberExpression member when TryGetInputName(member, out _) => null,
            MemberExpression { Computed: false, Property: Identifier { Name: "length" } } => "number",
            UnaryExpression unary when unary.Operator.ToString() is "LogicalNot" or "!" => "boolean",
            UnaryExpression unary when unary.Operator.ToString() is "UnaryPlus" or "+" or "UnaryNegation" or "-" =>
                "number",
            BinaryExpression binary when binary is not LogicalExpression => binary.Operator.ToString() switch
            {
                "Equality"
                or "StrictEquality"
                or "Inequality"
                or "StrictInequality"
                or "GreaterThan"
                or "GreaterThanOrEqual"
                or "LessThan"
                or "LessThanOrEqual" => "boolean",
                "Addition"
                or "Subtraction"
                or "Multiplication"
                or "Division"
                or "Remainder" when GetValueType(binary.Left) == "number" && GetValueType(binary.Right) == "number" =>
                    "number",
                _ => null,
            },
            ConditionalExpression conditional
                when GetValueType(conditional.Consequent) == GetValueType(conditional.Alternate) => GetValueType(
                conditional.Consequent
            ),
            CallExpression
            {
                Callee: MemberExpression { Computed: false, Property: Identifier { Name: "includes" or "endsWith" } }
            } call when !CallExpressionMatcher.IsConditionalCall(call) => "boolean",
            ParenthesizedExpression parenthesized => GetValueType(parenthesized.Expression),
            _ => null,
        };

    public bool TryGetInputName(MemberExpression member, out string name)
    {
        name = "";
        if (member.Object is not Identifier source || source.Name != ObjectParameterName || member.Optional)
            return false;
        name = member.Property switch
        {
            Identifier property when !member.Computed => property.Name,
            StringLiteral property when member.Computed => property.Value,
            _ => "",
        };
        return name.Length != 0;
    }

    public bool HasSafeStringDomain(Expression expression)
    {
        if (expression is Literal { Value: string text })
            return IsStableString(text);
        return expression is MemberExpression member
            && TryGetInputName(member, out var name)
            && InputOptions.TryGetValue(name, out var values)
            && values.All(IsStableString);
    }

    public static bool IsReservedString(string value) =>
        value.Equals("null", StringComparison.OrdinalIgnoreCase)
        || value.Equals("true", StringComparison.OrdinalIgnoreCase)
        || value.Equals("false", StringComparison.OrdinalIgnoreCase);

    private static bool IsStableString(string value) =>
        !value.Equals("null", StringComparison.OrdinalIgnoreCase)
        && (!value.Equals("true", StringComparison.OrdinalIgnoreCase) || value == "true")
        && (!value.Equals("false", StringComparison.OrdinalIgnoreCase) || value == "false");

    public object? ConvertBoolean(Expression expression)
    {
        if (--Budget.Remaining < 0)
            return Reject(ConditionalExpressionIssue.ExpansionLimit);
        if (
            expression is UnaryExpression numeric
            && numeric.Operator.ToString() is "UnaryPlus" or "+" or "UnaryNegation" or "-"
            && GetValueType(numeric.Argument) == "number"
        )
            return ConvertBoolean(numeric.Argument);
        if (expression is CallExpression call && CallExpressionMatcher.IsConditionalCall(call))
            return CallExpressionMatcher.InlineConditional(call, this, true);
        if (expression is ParenthesizedExpression parentheses)
            return ConvertBoolean(parentheses.Expression);
        if (expression is ConditionalExpression conditional)
        {
            if (
                conditional.Consequent is Literal { Value: false }
                && GuardIsImpliedBy(conditional.Test, conditional.Alternate, false)
            )
                return ConvertBoolean(conditional.Alternate);
            if (
                conditional.Alternate is Literal { Value: false }
                && GuardIsImpliedBy(conditional.Test, conditional.Consequent)
            )
                return ConvertBoolean(conditional.Consequent);
            var test = ConvertBoolean(conditional.Test);
            var consequent = WithAssumption(conditional.Test, true, () => ConvertBoolean(conditional.Consequent));
            var alternate = WithAssumption(conditional.Test, false, () => ConvertBoolean(conditional.Alternate));
            return test == null || consequent == null || alternate == null
                ? null
                : new object[] { "if", test, consequent, "else", alternate };
        }
        if (expression is LogicalExpression logical)
        {
            var function = logical.Operator.ToString() switch
            {
                "LogicalAnd" or "&&" => "and",
                "LogicalOr" or "||" => "or",
                _ => null,
            };
            if (function == "and" && GuardIsImpliedBy(logical.Left, logical.Right))
                return ConvertBoolean(logical.Right);
            if (function == "and" && GuardIsImpliedBy(logical.Right, logical.Left))
                return ConvertBoolean(logical.Left);
            var left = ConvertBoolean(logical.Left);
            var right = WithAssumption(logical.Left, function == "and", () => ConvertBoolean(logical.Right));
            return function == null || left == null || right == null ? null : new object[] { function, left, right };
        }
        if (expression is UnaryExpression unary && unary.Operator.ToString() is "LogicalNot" or "!")
        {
            var argument = ConvertBoolean(unary.Argument);
            return argument == null ? null : new object[] { "not", argument };
        }
        if (expression is Literal literal)
            return literal.Value switch
            {
                null => false,
                bool value => value,
                string value => value.Length != 0,
                int value => value != 0,
                long value => value != 0,
                double value => value != 0 && !double.IsNaN(value),
                _ => null,
            };
        if (expression is Identifier { Name: "undefined" })
            return false;
        if (GetValueType(expression) == "undefined")
            return false;
        if (expression is Identifier identifier && identifier.Name == ObjectParameterName)
            return true;
        if (expression is Identifier constant && GlobalConstants.TryGetValue(constant.Name, out var constantValue))
            return constantValue switch
            {
                null => false,
                bool boolean => boolean,
                string text => text.Length != 0,
                double number => number.CompareTo(0d) != 0 && !double.IsNaN(number),
                int number => number != 0,
                long number => number != 0,
                _ => null,
            };
        var valueType = GetValueType(expression);
        var converted = ConvertExpression(expression);
        if (converted == null)
            return null;
        if (valueType == "boolean")
            return expression is MemberExpression or Identifier
                ? new object[] { "equals", converted, true }
                : converted;
        if (valueType == "number")
        {
            return new object?[]
            {
                "or",
                new object[] { "greaterThan", converted, 0 },
                new object[] { "lessThan", converted, 0 },
            };
        }
        if (valueType == "string" && HasSafeStringDomain(expression))
            return new object?[]
            {
                "and",
                new object?[] { "notEquals", converted, null },
                new object[] { "notEquals", converted, "" },
            };
        return Reject(ConditionalExpressionIssue.Truthiness);
    }

    public object? ConvertExpression(Expression expression)
    {
        if (--Budget.Remaining < 0)
            return Reject(ConditionalExpressionIssue.ExpansionLimit);
        return expression switch
        {
            ParenthesizedExpression p => ConvertExpression(p.Expression),
            ConditionalExpression c => ConditionalExpressionMatcher.Match(c, this),
            BinaryExpression b
                when WindowLocationMatcher.IsWindowLocationHostAccess(b.Left)
                    || WindowLocationMatcher.IsWindowLocationHostAccess(b.Right) =>
                WindowLocationMatcher.MatchBinaryComparison(b),
            CallExpression c when WindowLocationMatcher.IsWindowLocationEndsWith(c) =>
                WindowLocationMatcher.MatchEndsWithCall(c),
            BinaryExpression b when TypeofMatcher.IsTypeof(b.Left) || TypeofMatcher.IsTypeof(b.Right) =>
                TypeofMatcher.Match(b, this),
            CallExpression c => CallExpressionMatcher.Match(c, this),
            UnaryExpression u
                when u.Operator.ToString()
                    is "+"
                        or "UnaryPlus"
                        or "!"
                        or "LogicalNot"
                        or "-"
                        or "UnaryMinus"
                        or "UnaryNegation" => UnaryPlusMatcher.Match(u, this),
            // A wrapped null distinguishes a JavaScript null from a failed conversion.
            Literal { Value: null } or Identifier { Name: "undefined" } => new object?[] { null },
            Literal l => l.Value is string or bool or int or long or double or float ? l.Value : null,
            MemberExpression m => PropertyAccessMatcher.Match(m, this),
            Identifier id => IdentifierMatcher.Match(id, this),
            LogicalExpression l => LogicalOperatorMatcher.Match(l, this),
            BinaryExpression b => BinaryComparisonMatcher.Match(b, this),
            _ => Reject(ConditionalExpressionIssue.Expression, expression.GetType().Name),
        };
    }
}
