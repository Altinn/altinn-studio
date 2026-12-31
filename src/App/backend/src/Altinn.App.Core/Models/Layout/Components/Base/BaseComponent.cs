using System.Collections.Immutable;
using System.Diagnostics;
using System.Text.Json;
using Altinn.App.Core.Internal.Expressions;
using Altinn.App.Core.Models.Expressions;
using Altinn.App.Core.Models.Immutable.Utils;

namespace Altinn.App.Core.Models.Layout.Components.Base;

/// <summary>
/// Abstract base class for all components in a layout.
/// This class provides common properties and methods that all components should implement.
/// </summary>
public abstract class BaseComponent
{
    /// <summary>
    /// Only components in this assembly can derive from <see cref="BaseComponent"/>.
    /// </summary>
    private protected BaseComponent() { }

    /// <summary>
    /// ID of the component (or pageName for pages)
    /// </summary>
    public required string Id { get; init; }

    /// <summary>
    /// The name of the page for the component
    /// </summary>
    public required string PageId { get; init; }

    /// <summary>
    /// Name of the layout that this component is part of
    /// </summary>
    public required string LayoutId { get; init; }

    /// <summary>
    /// Component type as written in the json file
    /// </summary>
    public required string Type { get; init; }

    /// <summary>
    /// Layout Expression that can be evaluated to see if the component should be hidden
    /// </summary>
    public required Expression Hidden { get; init; }

    /// <summary>
    /// Signal whether the data referenced by this component should be removed at the end of the task.
    /// </summary>
    public required Expression RemoveWhenHidden { get; init; }

    /// <summary>
    /// Layout Expression that can be evaluated to see if the component should be required
    /// </summary>
    public required Expression Required { get; init; }

    /// <summary>
    /// Layout Expression that can be evaluated to see if the component should be readOnly
    /// </summary>
    public required Expression ReadOnly { get; init; }

    /// <summary>
    /// Data model bindings for the component or group
    /// </summary>
    public required ImmutableOrderedDictionary<string, ModelBinding> DataModelBindings { get; init; }

    /// <summary>
    /// The text resource bindings for the component.
    /// </summary>
    public required ImmutableOrderedDictionary<string, Expression> TextResourceBindings { get; init; }

    /// <summary>
    /// Get the data model bindings that should be removed when the component is hidden,
    /// or should be kept when the component is not hidden.
    /// </summary>
    /// <returns>List of data references (with indexes) to remove when hidden, or keep when not hidden</returns>
    public virtual async Task<IEnumerable<DataReference>> GetDataReferencesToRemoveWhenHidden(ComponentContext context)
    {
        var references = new List<DataReference>();

        foreach (var binding in DataModelBindings.Values)
        {
            references.Add(await context.AddIndexes(binding));
        }

        return references;
    }

    /// <summary>
    /// Overridable method to determine if the component is hidden in the given context.
    /// </summary>
    public virtual async Task<bool> IsHidden(ComponentContext context)
    {
        var isHidden = await context.EvaluateExpression(Hidden);
        return isHidden.ToBoolLoose() ?? false;
    }

    /// <summary>
    /// Overridable method to determine if the component is required in the given context.
    /// </summary>
    public virtual async Task<bool> IsRequired(ComponentContext context)
    {
        var isRequired = await context.EvaluateExpression(Required);
        return isRequired.ToBoolLoose() ?? false;
    }

    /// <summary>
    /// Overridable method to determine if the component's data should be removed when hidden in the given context.
    /// </summary>
    public virtual async Task<bool> ShouldRemoveWhenHidden(ComponentContext context)
    {
        var removeWhenHidden = await context.EvaluateExpression(RemoveWhenHidden);
        // The default return should match AppSettings.RemoveHiddenData,
        // but currently we only run removal when it is true, so we set it to true here
        bool defaultShouldRemove = true;
        if (removeWhenHidden.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            // ToBoolLoose returns false when the value is null, but we want to return the default value in that case, so we check for null before calling ToBoolLoose()
            return defaultShouldRemove;
        }
        return removeWhenHidden.ToBoolLoose() ?? defaultShouldRemove;
    }

    /// <summary>
    /// Parse the Id property from a JsonElement
    /// </summary>
    private protected static string ParseId(JsonElement componentElement)
    {
        if (
            !componentElement.TryGetProperty("id", out JsonElement idElement)
            || idElement.ValueKind != JsonValueKind.String
        )
        {
            throw new JsonException($"Component must have a string 'id' property. Was {idElement.ValueKind}");
        }

        return idElement.GetString() ?? throw new UnreachableException();
    }

    /// <summary>
    /// Parse the Type property from a JsonElement
    /// </summary>
    private protected static string ParseType(JsonElement componentElement)
    {
        if (
            !componentElement.TryGetProperty("type", out JsonElement typeElement)
            || typeElement.ValueKind != JsonValueKind.String
        )
        {
            throw new JsonException($"Component must have a string 'type' property. Was {typeElement.ValueKind}");
        }

        return typeElement.GetString() ?? throw new UnreachableException();
    }

    /// <summary>
    /// Helper method to parse an expression from a JSON element.
    /// </summary>
    private protected static Expression ParseExpression(
        JsonElement componentElement,
        string property,
        ExpressionValue defaultValue
    )
    {
        if (componentElement.TryGetProperty(property, out var expressionElement))
        {
            return ExpressionConverter.ReadStatic(expressionElement);
        }

        return new Expression(defaultValue);
    }

    /// <summary>
    /// Parses the 'required' expression from a JSON element.
    /// </summary>
    private protected static Expression ParseRequiredExpression(JsonElement componentElement) =>
        ParseExpression(componentElement, "required", ExpressionValue.False);

    /// <summary>
    /// Parses the 'readOnly' expression from a JSON element.
    /// </summary>
    private protected static Expression ParseReadOnlyExpression(JsonElement componentElement) =>
        ParseExpression(componentElement, "readOnly", ExpressionValue.False);

    /// <summary>
    /// Parses the 'hidden' expression from a JSON element.
    /// </summary>
    private protected static Expression ParseHiddenExpression(JsonElement componentElement) =>
        ParseExpression(componentElement, "hidden", ExpressionValue.False);

    /// <summary>
    /// Parses the 'removeWhenHidden' expression from a JSON element.
    /// </summary>
    private protected static Expression ParseRemoveWhenHiddenExpression(JsonElement componentElement) =>
        ParseExpression(componentElement, "removeWhenHidden", ExpressionValue.True);

    /// <summary>
    /// Parses the data model bindings from a JSON element.
    /// </summary>
    private protected static ImmutableOrderedDictionary<string, ModelBinding> ParseDataModelBindings(
        JsonElement element
    )
    {
        if (
            !element.TryGetProperty("dataModelBindings", out JsonElement dataModelBindingsElement)
            || dataModelBindingsElement.ValueKind == JsonValueKind.Null
        )
        {
            // If the property is not present or is null, return an empty dictionary
            return ImmutableOrderedDictionary<string, ModelBinding>.Empty;
        }

        var modelBindings = new Dictionary<string, ModelBinding>();
        if (dataModelBindingsElement.ValueKind != JsonValueKind.Object)
        {
            throw new JsonException(
                $"Unexpected JSON token type '{dataModelBindingsElement.ValueKind}' for \"dataModelBindings\", expected '{nameof(JsonValueKind.Object)}'"
            );
        }

        foreach (var property in dataModelBindingsElement.EnumerateObject())
        {
            modelBindings[property.Name] = property.Value.ValueKind switch
            {
                JsonValueKind.String => new ModelBinding
                {
                    Field = property.Value.GetString() ?? throw new UnreachableException(),
                },
                JsonValueKind.Object => property.Value.Deserialize<ModelBinding>(),
                _ => throw new JsonException("dataModelBindings must be a string or an object"),
            };
        }

        // Keeps declaration order, which decides the order of required validation issues
        return modelBindings.ToImmutableOrderedDictionary();
    }

    /// <summary>
    /// Parses the text resource bindings from a JSON element.
    /// </summary>
    private protected static ImmutableOrderedDictionary<string, Expression> ParseTextResourceBindings(
        JsonElement element
    )
    {
        if (
            !element.TryGetProperty("textResourceBindings", out JsonElement textResourceBindingsElement)
            || textResourceBindingsElement.ValueKind == JsonValueKind.Null
        )
        {
            return ImmutableOrderedDictionary<string, Expression>.Empty;
        }
        if (textResourceBindingsElement.ValueKind != JsonValueKind.Object)
        {
            throw new JsonException(
                $"Unexpected JSON token type '{textResourceBindingsElement.ValueKind}' for \"textResourceBindings\", expected '{nameof(JsonValueKind.Object)}'"
            );
        }

        return textResourceBindingsElement.Deserialize<Dictionary<string, Expression>>()?.ToImmutableOrderedDictionary()
            ?? ImmutableOrderedDictionary<string, Expression>.Empty;
    }

    /// <summary>
    /// Parses the child references from a JSON element.
    /// Extracts the child component IDs from a JSON element, stripping any multipage group index.
    /// </summary>
    private protected static ImmutableArray<string> ParseChildReferences(JsonElement componentElement)
    {
        if (
            !componentElement.TryGetProperty("children", out JsonElement childrenElement)
            || childrenElement.ValueKind != JsonValueKind.Array
        )
        {
            throw new JsonException("Component must have a \"children\" property of type array.");
        }

        var childReferences = ImmutableArray.CreateBuilder<string>(childrenElement.GetArrayLength());
        foreach (var child in childrenElement.EnumerateArray())
        {
            childReferences.Add(StripPageIndexForGroupChild(child));
        }

        return childReferences.MoveToImmutable();
    }

    /// <summary>
    /// Utility function to strip the page index from a child ID in a multipage group.
    /// If the child ID is in the format "pageNumber:childId", it returns "childId".
    /// If the child ID does not contain a colon or the part before the colon is not a number, it returns the original child ID.
    /// </summary>
    private static string StripPageIndexForGroupChild(JsonElement child)
    {
        // Group children on multipage groups have the format "pageNumber:childId" (eg "1:child1")
        // These numbers can just be ignored for backend processing, so we strip them out.
        if (child.ValueKind != JsonValueKind.String)
        {
            throw new JsonException("Each child in the \"children\" array must be a string.");
        }
        // ! we just checked the value kind, so we can safely use GetString()
        var childId = child.GetString()!;
        var index = childId.IndexOf(':');
        if (index != -1 && childId[..index].All(c => c is >= '0' and <= '9'))
        {
            // Strip the index if everything before the colon is a number
            return childId[(index + 1)..];
        }

        return childId;
    }
}
