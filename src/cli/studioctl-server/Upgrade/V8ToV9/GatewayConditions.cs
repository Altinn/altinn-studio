using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9;

/// <summary>What a flow out of an exclusive gateway tests.</summary>
internal enum GatewayTest
{
    /// <summary><c>["equals", ["gatewayAction"], "reject"]</c>.</summary>
    Reject,

    /// <summary><c>["notEquals", ["gatewayAction"], "reject"]</c>.</summary>
    NotReject,

    /// <summary>Nothing: it is the gateway's default flow, or has no condition.</summary>
    Otherwise,

    /// <summary>Something else about <c>["gatewayAction"]</c>.</summary>
    OtherAction,

    /// <summary>Something other than <c>["gatewayAction"]</c>.</summary>
    Other,
}

/// <summary>
/// Reads what the flows out of an exclusive gateway test about <c>["gatewayAction"]</c>, the action the task before the
/// gateway ended with.
/// </summary>
internal static class GatewayConditions
{
    private const string GatewayAction = "gatewayAction";

    public static GatewayTest Test(V9ExclusiveGateway gateway, V9SequenceFlow flow)
    {
        if (gateway.DefaultFlowId is { } defaultId && defaultId == flow.Id || flow.ConditionExpression is null)
            return GatewayTest.Otherwise;
        if (
            FormsExpression.TryParse(flow.ConditionExpression, out var expression)
            && expression
                is FormsExpression.FunctionCall
                {
                    Function: var function,
                    Arguments: [
                        FormsExpression.FunctionCall { Function: var tested, Arguments.Count: 0 },
                        FormsExpression.Text { Value: "reject" },
                    ],
                }
            && tested.Trim() == GatewayAction
        )
        {
            switch (function.Trim())
            {
                case "equals":
                    return GatewayTest.Reject;
                case "notEquals":
                    return GatewayTest.NotReject;
            }
        }

        return ReadsAction(flow.ConditionExpression) ? GatewayTest.OtherAction : GatewayTest.Other;
    }

    /// <summary>Whether a condition reads <c>["gatewayAction"]</c>.</summary>
    public static bool ReadsAction(string condition) =>
        FormsExpression.TryParse(condition, out var expression)
            ? ReadsAction(expression)
            : condition.Contains(GatewayAction, StringComparison.Ordinal);

    private static bool ReadsAction(FormsExpression expression) =>
        expression is FormsExpression.FunctionCall call
        && (call.Function.Trim() == GatewayAction || call.Arguments.Any(ReadsAction));
}
