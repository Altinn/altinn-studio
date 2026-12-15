using System.Text.Json;
using System.Text.Json.Nodes;
using Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration.Models;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration.ConditionalRenderingRules;

/// <summary>
/// Injects hidden expressions into layout components
/// </summary>
internal sealed class ComponentHiddenExpressionInjector(LayoutFileManager layoutManager)
{
    /// <summary>
    /// Inject a hidden expression into a component
    /// </summary>
    public InjectionResult InjectHiddenExpression(
        string componentId,
        ConversionResult conversionResult,
        string ruleId,
        string? jsFunctionBody = null,
        string? ruleConfigJson = null
    )
    {
        if (layoutManager.FindComponentById(componentId) is not { } location)
            return new InjectionResult(componentId, InjectionStatus.ComponentNotFound);

        var (document, component) = location;
        var existing = component["hidden"];
        var manual = conversionResult.Failure is not null;
        var expression = manual
            ? ManualRuleMarker.Placeholder(ruleId)
            : JsonSerializer.SerializeToNode(conversionResult.Expression)
                ?? throw new InvalidOperationException("Failed to serialize expression");

        if (ContainsExpression(existing, expression))
            return new InjectionResult(
                componentId,
                manual ? InjectionStatus.PendingConversion : InjectionStatus.AlreadyApplied,
                document.EvidencePath
            );

        if (manual)
            ManualRuleMarker.AttachSource(component, ruleConfigJson, jsFunctionBody);

        component["hidden"] = existing is null
            ? expression
            : JsonSerializer.SerializeToNode(new object[] { "or", existing, expression })
                ?? throw new InvalidOperationException("Failed to serialize combined expression");
        document.MarkModified(requiresManualConversion: manual);

        var status = (manual, existing) switch
        {
            (true, _) => InjectionStatus.ConversionFailed,
            (false, null) => InjectionStatus.Success,
            _ => InjectionStatus.ExistingHiddenConflict,
        };
        return new InjectionResult(componentId, status, document.EvidencePath);
    }

    private static bool ContainsExpression(JsonNode? existing, JsonNode expected)
    {
        if (existing is null)
            return false;
        if (JsonNode.DeepEquals(existing, expected))
            return true;

        return existing is JsonArray { Count: > 1 } expression
            && expression[0] is JsonValue operation
            && operation.TryGetValue<string>(out var operationName)
            && operationName == "or"
            && expression.Skip(1).OfType<JsonNode>().Any(node => ContainsExpression(node, expected));
    }
}

internal sealed record InjectionResult(string ComponentId, InjectionStatus Status, AppPath? LayoutFile = null);

internal enum InjectionStatus
{
    Success,
    ComponentNotFound,
    ExistingHiddenConflict,
    AlreadyApplied,
    ConversionFailed,
    PendingConversion,
}
