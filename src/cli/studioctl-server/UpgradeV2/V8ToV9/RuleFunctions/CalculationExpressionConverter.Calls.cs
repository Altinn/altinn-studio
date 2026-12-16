using System.Globalization;
using Acornima.Ast;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9.RuleFunctions;

internal sealed partial class CalculationExpressionConverter
{
    private void Assign(AssignmentExpression assignment, Dictionary<string, Value> values)
    {
        var key = assignment.Left is Expression target ? Key(target) : null;
        if (key is null || _constants.Contains(key) || _helpers.ContainsKey(key) || IsBuiltin(key))
            throw new CalculationRejectedException(CalculationIssue.AssignmentTarget);
        var right = Read(assignment.Right, values);
        var op = assignment.Operator.ToString();
        if (op == "Assignment")
        {
            // An implicit local is safe only after assignment on this invocation. Branches
            // merge their common names, so a read depending on an earlier call is rejected.
            values[key] = right;
            return;
        }
        if (!values.TryGetValue(key, out var left))
            throw new CalculationRejectedException(CalculationIssue.UnassignedCompound);
        var function = op switch
        {
            "AdditionAssignment" => "plus",
            "SubtractionAssignment" => "minus",
            "MultiplicationAssignment" => "multiply",
            _ => throw new CalculationRejectedException(CalculationIssue.CompoundOperator),
        };
        if (op == "AdditionAssignment" && (left.Kind == Kind.String || right.Kind == Kind.String))
            throw new CalculationRejectedException(CalculationIssue.StringAddition);
        var a = Numeric(left).Expression;
        var b = Numeric(right).Expression;
        values[key] = new(Make(function, a, b), Kind.Number);
    }

    private static bool IsBuiltin(string name) =>
        name
            is "undefined"
                or "NaN"
                or "Infinity"
                or "Math"
                or "Number"
                or "String"
                or "Boolean"
                or "Object"
                or "Array"
                or "parseInt"
                or "parseFloat"
                or "isNaN";

    private static bool ContainsReturn(Statement? statement) =>
        statement switch
        {
            ReturnStatement => true,
            BlockStatement block => block.Body.Any(ContainsReturn),
            IfStatement branch => ContainsReturn(branch.Consequent) || ContainsReturn(branch.Alternate),
            _ => false,
        };

    private FormsExpression ReadTruthy(Expression expression, Dictionary<string, Value> values)
    {
        if (expression is UnaryExpression unary && unary.Operator.ToString() == "UnaryPlus")
        {
            var argument = Read(unary.Argument, values);
            if (argument.Kind == Kind.Number)
                return Truthy(argument);
        }
        return ExpressionSimplifier.Simplify(Truthy(Read(expression, values)));
    }

    private bool TryNumericDefault(
        ConditionalExpression conditional,
        Dictionary<string, Value> values,
        out Value result
    )
    {
        result = new(Null, Kind.Undefined);
        var key = Key(conditional.Test);
        if (key is null || !values.TryGetValue(key, out var input) || input.Kind != Kind.Number)
            return false;
        var consequent = conditional.Consequent;
        if (consequent is UnaryExpression unary && unary.Operator.ToString() == "UnaryPlus")
            consequent = unary.Argument;
        if (Key(consequent) != key || conditional.Alternate is not Literal { Value: 0 or 0d })
            return false;
        result = NumberOrZero(input);
        return true;
    }

    private static Value NumberOrZero(Value value) =>
        value.Kind switch
        {
            Kind.Number => value.MayBeMissing ? new(Make("plus", value.Expression, Num(0)), Kind.Number) : value,
            Kind.Null => new(Num(0), Kind.Number),
            _ => throw new CalculationRejectedException(CalculationIssue.NumericValue),
        };

    private static bool IsZero(Value value) =>
        value.Kind == Kind.Number && value.Expression is FormsExpression.Number { Value: 0 };

    private bool TryConstantMember(Expression expression, Dictionary<string, Value> values, out Value result)
    {
        result = new(Null, Kind.Undefined);
        if (
            expression
                is MemberExpression
                {
                    Object: Identifier { Name: "Number" },
                    Property: Identifier { Name: "MAX_SAFE_INTEGER" },
                    Computed: false,
                }
            && !values.ContainsKey("Number")
            && _parameter != "Number"
        )
        {
            result = new(Num(9007199254740991d), Kind.Number, NonZero: true);
            return true;
        }
        if (
            expression is MemberExpression { Object: Identifier obj, Computed: true, Property: Expression property }
            && obj.Name == _parameter
        )
        {
            var field = Read(property, values);
            if (field.Expression is not FormsExpression.Text { Value: var name })
                throw new CalculationRejectedException(CalculationIssue.DynamicInput);
            if (!values.TryGetValue("input:" + name, out var configured))
                throw new CalculationRejectedException(CalculationIssue.UnconfiguredInput, name);
            result = configured;
            return true;
        }
        return false;
    }

    private Value ReadCall(CallExpression call, Dictionary<string, Value> values)
    {
        if (TryReadSelectionEvery(call, values, out var every))
            return every;
        if (
            call.Callee is Identifier helperName
            && !values.ContainsKey(helperName.Name)
            && _parameter != helperName.Name
            && _helpers.TryGetValue(helperName.Name, out var helper)
        )
            return ReadHelper(helperName.Name, helper, call, values);
        if (call.Callee is Identifier builtin && !values.ContainsKey(builtin.Name) && _parameter != builtin.Name)
        {
            if (call.Arguments.Count != 1 || call.Arguments[0] is not Expression argument)
                throw new CalculationRejectedException(CalculationIssue.NumericArguments);
            var value = Read(argument, values);
            if (
                builtin.Name == "parseInt"
                && value.Expression is FormsExpression.Text { Value: var digits }
                && int.TryParse(digits, NumberStyles.Integer, CultureInfo.InvariantCulture, out var integer)
            )
                return new(Num(integer), Kind.Number, NonZero: integer != 0);
            return builtin.Name switch
            {
                "String" when value.Kind == Kind.Number && !value.MayBeMissing => NumericText(value),
                "Number" when value.Kind == Kind.Number => Numeric(value),
                "parseFloat" when value.Kind == Kind.Number && !value.MayBeMissing => value,
                "isNaN" when value.Kind == Kind.Number && !value.MayBeMissing => new(Bool(false), Kind.Boolean),
                _ => throw new CalculationRejectedException(CalculationIssue.UnprovenNumber),
            };
        }
        if (call.Callee is not MemberExpression { Computed: false, Property: Identifier method } member)
            throw new CalculationRejectedException(CalculationIssue.Call);
        if (member.Object is Identifier owner && !values.ContainsKey(owner.Name) && owner.Name != _parameter)
        {
            if (
                owner.Name == "Math"
                && method.Name == "round"
                && call.Arguments.Count == 1
                && call.Arguments[0] is Expression argument
            )
            {
                var number = ExpressionSimplifier.Simplify(Numeric(Read(argument, values)).Expression);
                if (number is FormsExpression.Number { Value: var constant })
                {
                    var floor = Math.Floor(constant);
                    return new(Num(constant - floor < 0.5 ? floor : floor + 1), Kind.Number);
                }
                throw new CalculationRejectedException(CalculationIssue.Rounding);
            }
            if (
                owner.Name == "Number"
                && method.Name == "isFinite"
                && call.Arguments.Count == 1
                && call.Arguments[0] is Expression finite
            )
            {
                var value = Read(finite, values);
                if (value.Kind == Kind.Number && !value.MayBeMissing)
                    return new(Bool(true), Kind.Boolean);
            }
        }
        var receiver = Read(member.Object, values);
        if (
            method.Name == "toString"
            && call.Arguments.Count == 0
            && receiver.Kind == Kind.Number
            && !receiver.MayBeMissing
        )
            return NumericText(receiver);
        if (method.Name == "toFixed")
            throw new CalculationRejectedException(CalculationIssue.Rounding);
        if (
            method.Name == "includes"
            && call.Arguments.Count == 1
            && call.Arguments[0] is Expression searched
            && receiver.Kind == Kind.String
            && (receiver.SelectionString || receiver.NumericString)
        )
        {
            var needle = Read(searched, values);
            if (needle.Kind != Kind.String || needle.MayBeMissing)
                throw new CalculationRejectedException(CalculationIssue.MembershipType);
            var contains = Make("contains", receiver.Expression, needle.Expression);
            if (receiver.MayBeMissing && !member.Optional && !call.Optional)
                throw new CalculationRejectedException(CalculationIssue.MissingMember);
            return new(
                receiver.MayBeMissing
                    ? Make("if", Make("equals", receiver.Expression, Null), Null, contains)
                    : contains,
                Kind.Boolean,
                MayBeMissing: receiver.MayBeMissing,
                MayBeUndefined: receiver.MayBeMissing
            );
        }
        throw new CalculationRejectedException(CalculationIssue.Method, method.Name);
    }

    private Dictionary<string, Value>? _helperScope;

    private Value ReadHelper(string name, IFunction helper, CallExpression call, Dictionary<string, Value> values)
    {
        // Arguments run in the caller before entering the helper. f(f(value)) is not
        // recursion, and both argument evaluation and parameter binding must follow JS order.
        var arguments = call.Arguments.Select(argument => Read(argument, values)).ToList();
        if (_activeHelpers.Count == 0)
            _helperScope = new(values, StringComparer.Ordinal);
        if (
            helper.Async
            || helper.Generator
            || helper.Params.Count != call.Arguments.Count
            || !_activeHelpers.Add(name)
        )
            throw new CalculationRejectedException(CalculationIssue.HelperCall);
        try
        {
            var locals = new Dictionary<string, Value>(
                _helperScope ?? throw new InvalidOperationException(),
                StringComparer.Ordinal
            );
            for (var index = 0; index < helper.Params.Count; index++)
            {
                if (helper.Params[index] is not Identifier parameter || parameter.Name == _parameter)
                    throw new CalculationRejectedException(CalculationIssue.HelperParameter);
                locals[parameter.Name] = arguments[index];
            }
            if (
                arguments.Count == 1
                && !locals.ContainsKey("Number")
                && !locals.ContainsKey("isNaN")
                && _parameter is not ("Number" or "isNaN")
                && IsNumericDefaultHelper(helper)
            )
                return NumberOrZero(arguments[0]);
            // General helpers may calculate and return values, but cannot assign captured
            // variables or model fields. This keeps inlining independent of invocation order.
            if (helper.Body is BlockStatement body)
            {
                if (!PureHelperBody(body))
                    throw new CalculationRejectedException(CalculationIssue.HelperEffects);
                ReserveBuiltinBindings(body.Body.ToArray(), locals);
                return Execute(body.Body.ToArray(), locals);
            }
            if (helper.Body is Expression expression)
                return Read(expression, locals);
            throw new CalculationRejectedException(CalculationIssue.HelperBody);
        }
        finally
        {
            _activeHelpers.Remove(name);
            if (_activeHelpers.Count == 0)
                _helperScope = null;
        }
    }

    private static bool PureHelperBody(BlockStatement block) =>
        block.Body.All(statement =>
            statement switch
            {
                VariableDeclaration declaration => declaration.Declarations.All(variable =>
                    variable.Id is Identifier && variable.Init is not IFunction
                ),
                ReturnStatement or EmptyStatement => true,
                _ => false,
            }
        );

    private static bool IsNumericDefaultHelper(IFunction helper)
    {
        if (
            helper.Params.Count != 1
            || helper.Params[0] is not Identifier parameter
            || helper.Body is not BlockStatement { Body.Count: 2 } body
            || body.Body[0] is not VariableDeclaration { Declarations.Count: 1 } declaration
            || declaration.Declarations[0].Id is not Identifier local
            || declaration.Declarations[0].Init
                is not CallExpression { Callee: Identifier { Name: "Number" }, Arguments.Count: 1 } cast
            || cast.Arguments[0] is not Identifier input
            || input.Name != parameter.Name
            || body.Body[1] is not ReturnStatement { Argument: ConditionalExpression conditional }
            || conditional.Test is not CallExpression { Callee: Identifier { Name: "isNaN" }, Arguments.Count: 1 } check
            || check.Arguments[0] is not Identifier checkedName
            || checkedName.Name != local.Name
            || conditional.Consequent is not Literal { Value: 0 or 0d }
            || conditional.Alternate is not Identifier returned
            || returned.Name != local.Name
        )
            return false;
        return parameter.Name is not ("Number" or "isNaN") && local.Name is not ("Number" or "isNaN");
    }

    private Value ReadTemplate(TemplateLiteral template, Dictionary<string, Value> values)
    {
        var terms = new List<FormsExpression>();
        var hasSafeLiteral = false;
        for (var index = 0; index < template.Quasis.Count; index++)
        {
            var text =
                template.Quasis[index].Value.Cooked
                ?? throw new CalculationRejectedException(CalculationIssue.TemplateLiteral);
            if (text.Length > 0)
            {
                terms.Add(Text(text));
                hasSafeLiteral |= text.Any(character => !"nulltruefalse".Contains(char.ToLowerInvariant(character)));
            }
            if (index < template.Expressions.Count)
            {
                var value = Read(template.Expressions[index], values);
                if (value.MayBeMissing || value.Kind is not (Kind.Number or Kind.Boolean or Kind.String))
                    throw new CalculationRejectedException(CalculationIssue.TemplateValue);
                terms.Add(value.Kind == Kind.Number ? NumericText(value).Expression : value.Expression);
            }
        }
        if (terms.All(term => term is FormsExpression.Text))
        {
            var text = string.Concat(terms.OfType<FormsExpression.Text>().Select(term => term.Value));
            if (text.ToLowerInvariant() is "null" or "true" or "false")
                throw new CalculationRejectedException(CalculationIssue.ReservedTemplate);
            return new(Text(text), Kind.String);
        }
        if (!hasSafeLiteral)
            throw new CalculationRejectedException(CalculationIssue.PossibleReservedTemplate);
        return new(Make("concat", [.. terms]), Kind.String);
    }

    private static Value NumericText(Value value)
    {
        var simplified = ExpressionSimplifier.Simplify(value.Expression);
        if (simplified is FormsExpression.Number { Value: var constant })
        {
            return new(Text(constant == 0 ? "0" : constant.ToString(CultureInfo.InvariantCulture)), Kind.String);
        }
        return new(Make("concat", Text(""), Make("plus", value.Expression, Num(0))), Kind.String);
    }

    private static FormsExpression NumericEquals(FormsExpression left, FormsExpression right) =>
        Make("and", Make("greaterThanEq", left, right), Make("lessThanEq", left, right));
}
