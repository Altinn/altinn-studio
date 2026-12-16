using System.Text.Json.Nodes;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.Upgrade;

/// <summary>Expressions written as the JSON of a layout page, to state them in a test.</summary>
internal static class ExpressionJson
{
    public static FormsExpression Parse(string json)
    {
        Assert.True(FormsExpression.TryParse(json, out var expression), json);
        return expression;
    }

    public static string Of(FormsExpression expression) => Node(expression)?.ToJsonString() ?? "null";

    private static JsonNode? Node(FormsExpression expression) =>
        expression switch
        {
            FormsExpression.Text text => JsonValue.Create(text.Value),
            FormsExpression.Number number => JsonValue.Create(number.Value),
            FormsExpression.Bool boolean => JsonValue.Create(boolean.Value),
            FormsExpression.FunctionCall call => new JsonArray([
                JsonValue.Create(call.Function),
                .. call.Arguments.Select(Node),
            ]),
            _ => null,
        };
}
