using Acornima.Ast;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration.ConditionalRenderingMatchers;

/// <summary>
/// Converts string searches and pure calls to other conditional functions.
/// </summary>
internal class CallExpressionMatcher : IExpressionMatcher
{
    public bool CanMatch(Expression expression) => expression is CallExpression;

    public object? Match(Expression expression, ConversionContext context)
    {
        if (expression is not CallExpression call || call.Callee is not MemberExpression { Computed: false } member)
            return null;
        if (IsConditionalCall(call))
            return InlineConditional(call, context, false);
        if (member.Property is not Identifier { Name: "includes" } || call.Arguments.Count != 1)
        {
            return context.Reject(ConditionalExpressionIssue.CallShape);
        }
        if (context.GetValueType(member.Object) != "string" || !context.HasSafeStringDomain(member.Object))
        {
            return context.Reject(ConditionalExpressionIssue.SearchDomain);
        }
        if (
            context.GetValueType(call.Arguments[0]) != "string"
            || !context.HasSafeStringDomain(call.Arguments[0])
            || !context.IsDefinitelyNonNull(call.Arguments[0])
        )
        {
            return context.Reject(ConditionalExpressionIssue.SearchText);
        }
        var subject = context.ConvertExpression(member.Object);
        var search = context.ConvertExpression(call.Arguments[0]);
        return subject == null || search == null ? null : new object[] { "contains", subject, search };
    }

    public static bool IsConditionalCall(CallExpression call) =>
        call.Callee
            is MemberExpression
            {
                Computed: false,
                Object: Identifier { Name: "conditionalRuleHandlerObject" },
                Property: Identifier,
            };

    public static object? InlineConditional(CallExpression call, ConversionContext context, bool booleanResult)
    {
        if (call.Callee is not MemberExpression { Property: Identifier method })
            return null;
        if (!context.FunctionDefinitions.TryGetValue(method.Name, out var function))
        {
            return context.Reject(ConditionalExpressionIssue.HelperMissing, method.Name);
        }
        if (
            call.Arguments.Count != 1
            || call.Arguments[0] is not Identifier argument
            || argument.Name != context.ObjectParameterName
        )
        {
            return context.Reject(ConditionalExpressionIssue.HelperArgument);
        }
        if (!context.ActiveFunctions.Add(method.Name))
        {
            return context.Reject(ConditionalExpressionIssue.RecursiveHelper, method.Name);
        }
        try
        {
            if (!context.ParsedFunctions.TryGetValue(method.Name, out var parsed))
            {
                parsed = new JavaScriptExpressionParser().ParseFunction(function.Implementation);
                context.ParsedFunctions.Add(method.Name, parsed);
            }
            if (!parsed.Success || parsed.ReturnExpression == null)
            {
                return context.Reject(
                    parsed.Failure ?? new ConditionalFailure.Expression(ConditionalExpressionIssue.HelperParse)
                );
            }
            if (
                parsed.AllStatements?.Any(statement => ContainsInputAssignment(statement, parsed.ObjectParameterName))
                == true
            )
            {
                return context.Reject(ConditionalExpressionIssue.HelperMutation);
            }
            var nested = new ConversionContext
            {
                InputParams = context.InputParams,
                ObjectParameterName = parsed.ObjectParameterName,
                InputTypes = context.InputTypes,
                InputOptions = context.InputOptions,
                Matchers = context.Matchers,
                GlobalConstants = context.GlobalConstants,
                FunctionDefinitions = context.FunctionDefinitions,
                ActiveFunctions = context.ActiveFunctions,
                Budget = context.Budget,
                ParsedFunctions = context.ParsedFunctions,
                KnownNonNullInputs = new(context.KnownNonNullInputs, StringComparer.Ordinal),
                KnownNonZeroInputs = new(context.KnownNonZeroInputs, StringComparer.Ordinal),
            };
            if (
                parsed.EvaluatedExpressions.Any(evaluated =>
                    !nested.IsPureValue(evaluated) && nested.ConvertExpression(evaluated) == null
                )
            )
                return context.Reject(
                    nested.Failure ?? new ConditionalFailure.Expression(ConditionalExpressionIssue.HelperInitializer)
                );
            var result = booleanResult
                ? nested.ConvertBoolean(parsed.ReturnExpression)
                : nested.ConvertExpression(parsed.ReturnExpression);
            context.RequiresEnvironmentSettings |= nested.RequiresEnvironmentSettings;
            return result
                ?? context.Reject(
                    nested.Failure ?? new ConditionalFailure.Expression(ConditionalExpressionIssue.HelperReturn)
                );
        }
        finally
        {
            context.ActiveFunctions.Remove(method.Name);
        }
    }

    private static bool ContainsInputAssignment(Node node, string parameter) =>
        node is AssignmentExpression { Left: MemberExpression { Object: Identifier source } }
            && source.Name == parameter
        || node.ChildNodes.Any(child => ContainsInputAssignment(child, parameter));
}
