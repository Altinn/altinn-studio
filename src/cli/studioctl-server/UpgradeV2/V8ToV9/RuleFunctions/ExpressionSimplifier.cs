using Altinn.Studio.Common.Domain.App;
using Call = Altinn.Studio.Common.Domain.App.FormsExpression.FunctionCall;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9.RuleFunctions;

// These rewrites preserve evaluation order. In particular, arithmetic on the right of another operation is not
// regrouped: floating point addition is not associative.
internal static class ExpressionSimplifier
{
    public static FormsExpression Simplify(FormsExpression expression)
    {
        if (expression is not Call call)
            return expression;
        var arguments = call.Arguments.Select(Simplify).ToArray();
        return call.Function switch
        {
            "not" when arguments.Length == 1 => SimplifyNot(arguments),
            "and" or "or" => SimplifyBoolean(call.Function, arguments),
            "if" when arguments.Length == 4 && arguments[2] is FormsExpression.Text { Value: "else" } =>
                SimplifyConditional(arguments),
            "plus" => SimplifyAddition(arguments),
            _ => SimplifyComparison(call.Function, arguments),
        };
    }

    private static FormsExpression SimplifyNot(FormsExpression[] arguments)
    {
        if (arguments[0] is FormsExpression.Bool boolean)
            return new FormsExpression.Bool(!boolean.Value);
        if (arguments[0] is Call { Function: "not", Arguments: [var inner] } && IsBoolean(inner))
            return inner;
        return Make("not", arguments);
    }

    private static FormsExpression SimplifyBoolean(string name, FormsExpression[] arguments)
    {
        var terms = new List<FormsExpression>();
        foreach (var argument in arguments)
        {
            if (argument is FormsExpression.Bool boolean)
            {
                if (boolean.Value == (name == "or"))
                    return boolean;
                continue;
            }
            var children =
                argument is Call nested && nested.Function == name ? [.. nested.Arguments] : new[] { argument };
            foreach (var child in children)
            {
                if (!terms.Contains(child))
                    terms.Add(child);
            }
        }
        if (terms.Count == 0)
            return new FormsExpression.Bool(name == "and");
        if (terms.Count == 1 && IsBoolean(terms[0]))
            return terms[0];
        return Make(name, [.. terms]);
    }

    private static FormsExpression SimplifyConditional(FormsExpression[] arguments)
    {
        var condition = arguments[0];
        var yes = WithCondition(arguments[1], condition, true);
        var no = WithCondition(arguments[3], condition, false);
        if (condition is FormsExpression.Bool boolean)
            return boolean.Value ? yes : no;
        if (yes == no)
            return yes;
        if (
            yes is FormsExpression.Bool { Value: true }
            && no is FormsExpression.Bool { Value: false }
            && IsBoolean(condition)
        )
            return condition;
        if (yes is FormsExpression.Bool { Value: false } && no is FormsExpression.Bool { Value: true })
            return Simplify(Make("not", condition));
        if (condition is Call { Function: "not", Arguments: [var negated] })
            return Simplify(Make("if", negated, no, Else, yes));
        return Make("if", condition, yes, Else, no);
    }

    private static FormsExpression SimplifyAddition(FormsExpression[] arguments)
    {
        var terms = arguments.ToList();
        // The outer sum already gives a missing numeric operand the same zero default.
        for (var index = 0; index < terms.Count; index++)
        {
            if (
                terms[index] is Call { Function: "plus" } inner
                && (inner.Arguments.Count == 1 || (inner.Arguments.Count == 2 && IsZero(inner.Arguments[1])))
            )
                terms[index] = inner.Arguments[0];
        }
        // A nested sum rounds back to double before its parent runs. Flattening it can change that value. Keep one
        // explicit numeric operation, including its missing-value default.
        if (terms.Count > 1)
            terms.RemoveAll(IsZero);
        if (terms.Count == 0)
            return new FormsExpression.Number(0);
        if (
            terms.All(term =>
                term is FormsExpression.Number { Value: var number }
                && number.CompareTo(Math.Truncate(number)) == 0
                && Math.Abs(number) <= 1000000
            )
        )
            return new FormsExpression.Number(terms.Sum(term => ((FormsExpression.Number)term).Value));
        return Make("plus", [.. terms]);
    }

    private static FormsExpression SimplifyComparison(string name, FormsExpression[] arguments)
    {
        if (
            name is "greaterThan" or "greaterThanEq" or "lessThan" or "lessThanEq"
            && arguments is [FormsExpression.Number { Value: var left }, FormsExpression.Number { Value: var right }]
        )
        {
            return new FormsExpression.Bool(
                name switch
                {
                    "greaterThan" => left > right,
                    "greaterThanEq" => left >= right,
                    "lessThan" => left < right,
                    _ => left <= right,
                }
            );
        }
        return Make(name, arguments);
    }

    private static FormsExpression WithCondition(FormsExpression expression, FormsExpression condition, bool truthy)
    {
        if (expression is not Call call)
            return expression;
        // Both branches are evaluated eagerly. Keep explicit safe divisors even inside a branch whose source
        // JavaScript would not have evaluated them.
        if (call.Function == "divide")
            return expression;
        if (IsBoolean(call) && call == condition)
            return new FormsExpression.Bool(truthy);
        if (
            NumericDiscriminator(call) is { } discriminator
            && truthy
            && NumericDiscriminator(condition) is { } known
            && discriminator.Subject == known.Subject
        )
            return new FormsExpression.Bool(discriminator.Value.CompareTo(known.Value) == 0);
        var substituted = Make(
            call.Function,
            [.. call.Arguments.Select(argument => WithCondition(argument, condition, truthy))]
        );
        return call == substituted ? substituted : Simplify(substituted);
    }

    private static (FormsExpression Subject, double Value)? NumericDiscriminator(FormsExpression expression)
    {
        if (
            expression
                is Call
                {
                    Function: "and",
                    Arguments: [
                        Call { Function: "greaterThanEq", Arguments: [var lowerSubject, var lowerValue] },
                        Call { Function: "lessThanEq", Arguments: [var upperSubject, var upperValue] },
                    ],
                }
            && lowerSubject == upperSubject
            && lowerValue == upperValue
            && lowerValue is FormsExpression.Number { Value: var value }
        )
            return (lowerSubject, value);
        return null;
    }

    private static readonly FormsExpression.Text Else = new("else");

    private static Call Make(string name, params FormsExpression[] arguments) => new(name, [.. arguments]);

    // Raw data-model reads can be null, strings or numbers. Removing their boolean conversion would change the value
    // returned by the expression.
    private static bool IsBoolean(FormsExpression expression) =>
        expression is FormsExpression.Bool
        || expression
            is Call
            {
                Function: "not"
                    or "and"
                    or "or"
                    or "equals"
                    or "notEquals"
                    or "greaterThan"
                    or "greaterThanEq"
                    or "lessThan"
                    or "lessThanEq"
                    or "contains"
                    or "notContains"
                    or "startsWith"
                    or "endsWith",
            };

    private static bool IsZero(FormsExpression expression) => expression is FormsExpression.Number { Value: 0 };
}
