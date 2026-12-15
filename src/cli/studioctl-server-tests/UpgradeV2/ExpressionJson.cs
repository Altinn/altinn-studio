using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.UpgradeV2;

/// <summary>Expressions written as the JSON of a layout page, to state them in a test.</summary>
internal static class ExpressionJson
{
    public static FormsExpression Parse(string json) => Read(JsonNode.Parse(json));

    public static string Of(FormsExpression expression) => Node(expression)?.ToJsonString() ?? "null";

    private static FormsExpression Read(JsonNode? node) =>
        node switch
        {
            null => FormsExpression.Null.Value,
            JsonArray { Count: > 0 } call when call[0] is JsonValue name => new FormsExpression.FunctionCall(
                name.GetValue<string>(),
                [.. call.Skip(1).Select(Read)]
            ),
            JsonValue value when value.GetValueKind() == JsonValueKind.String => new FormsExpression.Text(
                value.GetValue<string>()
            ),
            JsonValue value when value.GetValueKind() is JsonValueKind.True or JsonValueKind.False =>
                new FormsExpression.Bool(value.GetValue<bool>()),
            JsonValue value => new FormsExpression.Number(
                double.Parse(value.ToJsonString(), CultureInfo.InvariantCulture)
            ),
            _ => throw new ArgumentException("Not an expression.", nameof(node)),
        };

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
