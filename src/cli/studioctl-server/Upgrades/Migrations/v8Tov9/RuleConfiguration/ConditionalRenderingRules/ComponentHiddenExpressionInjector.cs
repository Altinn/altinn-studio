using System.Text.Json;
using System.Text.Json.Nodes;
using Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration.Models;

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
        // Find the component
        var componentLocation = layoutManager.FindComponentById(componentId);
        if (componentLocation == null)
        {
            return new InjectionResult(componentId, InjectionStatus.ComponentNotFound);
        }

        var (document, component) = componentLocation.Value;
        var layoutFile = document.RelativePath;

        // Check for existing hidden property
        bool hasExistingHidden = component["hidden"] is not null;
        JsonNode? existingHiddenExpression = null;
        if (hasExistingHidden)
        {
            existingHiddenExpression = component["hidden"]?.DeepClone();
        }

        // Handle conversion failure
        if (conversionResult.Status == ConversionStatus.Failed)
        {
            var placeholder = $"__MANUAL_CONVERSION_REQUIRED_{ruleId}__";
            if (ContainsExpression(existingHiddenExpression, JsonValue.Create(placeholder)))
            {
                return new InjectionResult(componentId, InjectionStatus.PendingConversion, layoutFile);
            }

            // Store the rule config and JS function in a comment property for developer reference
            var commentInfo = "";
            if (!string.IsNullOrEmpty(ruleConfigJson))
            {
                commentInfo += $"Rule config: {ruleConfigJson}";
            }
            if (!string.IsNullOrEmpty(jsFunctionBody))
            {
                if (!string.IsNullOrEmpty(commentInfo))
                {
                    commentInfo += " | ";
                }
                commentInfo += $"Original JS function: {jsFunctionBody}";
            }

            component["_conversionFailureInfo"] = commentInfo;

            // Inject placeholder that will be replaced with invalid JSON
            var placeholderNode = JsonValue.Create(placeholder);
            if (placeholderNode == null)
            {
                throw new InvalidOperationException("Failed to create placeholder node");
            }

            // If there's an existing hidden expression, combine with 'or'
            JsonNode finalExpression;
            if (existingHiddenExpression != null)
            {
                var serializedNode = JsonSerializer.SerializeToNode(
                    new object[] { "or", existingHiddenExpression, placeholderNode }
                );
                if (serializedNode == null)
                {
                    throw new InvalidOperationException("Failed to serialize combined expression");
                }
                finalExpression = serializedNode;
            }
            else
            {
                finalExpression = placeholderNode;
            }

            component["hidden"] = finalExpression;
            document.MarkModified(requiresManualConversion: true);

            return new InjectionResult(componentId, InjectionStatus.ConversionFailed, layoutFile);
        }

        // Inject the successfully converted expression
        var expressionNode = JsonSerializer.SerializeToNode(conversionResult.Expression);
        if (expressionNode == null)
        {
            throw new InvalidOperationException("Failed to serialize expression");
        }

        if (ContainsExpression(existingHiddenExpression, expressionNode))
        {
            return new InjectionResult(componentId, InjectionStatus.AlreadyApplied, layoutFile);
        }

        // If there's an existing hidden expression, combine with 'or'
        JsonNode finalHiddenExpression;
        if (existingHiddenExpression != null)
        {
            var serializedNode = JsonSerializer.SerializeToNode(
                new object[] { "or", existingHiddenExpression, expressionNode }
            );
            if (serializedNode == null)
            {
                throw new InvalidOperationException("Failed to serialize combined expression");
            }
            finalHiddenExpression = serializedNode;
        }
        else
        {
            finalHiddenExpression = expressionNode;
        }

        component["hidden"] = finalHiddenExpression;
        document.MarkModified();

        var status = hasExistingHidden ? InjectionStatus.ExistingHiddenConflict : InjectionStatus.Success;
        return new InjectionResult(componentId, status, layoutFile);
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

internal sealed record InjectionResult(string ComponentId, InjectionStatus Status, string? LayoutFile = null);

internal enum InjectionStatus
{
    Success,
    ComponentNotFound,
    ExistingHiddenConflict,
    AlreadyApplied,
    ConversionFailed,
    PendingConversion,
}
