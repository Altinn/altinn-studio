using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using Altinn.App.Core.Models.Layout.Components.Base;

namespace Altinn.App.Core.Models.Layout.Components;

/// <summary>
/// This class represents a component that references other components and displays them in a card-like format.
/// </summary>
public sealed class CardsComponent : ReferenceComponent
{
    /// <summary>
    /// Parser for CardsComponent
    /// </summary>
    /// <param name="componentElement">The component in the layout</param>
    /// <param name="pageId">The page the component is on</param>
    /// <param name="layoutId">The layout folder of the page</param>
    /// <param name="cards">The cards from <see cref="ParseCards"/></param>
    /// <param name="children">The components named in <paramref name="cards"/>, in order</param>
    internal static CardsComponent Parse(
        JsonElement componentElement,
        string pageId,
        string layoutId,
        ImmutableArray<CardsConfig> cards,
        ImmutableArray<BaseLayoutComponent> children
    )
    {
        return new CardsComponent()
        {
            // BaseComponent properties
            Id = ParseId(componentElement),
            Type = ParseType(componentElement),
            PageId = pageId,
            LayoutId = layoutId,
            Required = ParseRequiredExpression(componentElement),
            ReadOnly = ParseReadOnlyExpression(componentElement),
            Hidden = ParseHiddenExpression(componentElement),
            RemoveWhenHidden = ParseRemoveWhenHiddenExpression(componentElement),
            DataModelBindings = ParseDataModelBindings(componentElement),
            TextResourceBindings = ParseTextResourceBindings(componentElement),
            // CardsComponent properties
            Cards = cards,
            Children = children,
        };
    }

    /// <summary>
    /// Parse the "cards" property, which names the children of the component.
    /// </summary>
    internal static ImmutableArray<CardsConfig> ParseCards(JsonElement componentElement)
    {
        if (
            !componentElement.TryGetProperty("cards", out JsonElement cardsElement)
            || cardsElement.ValueKind != JsonValueKind.Array
        )
        {
            throw new JsonException(
                $"{ParseType(componentElement)} component must have a \"cards\" property of type array."
            );
        }

        return cardsElement.Deserialize<ImmutableArray<CardsConfig>>();
    }

    /// <summary>
    /// Configuration for the cards in the CardsComponent.
    /// </summary>
    public required ImmutableArray<CardsConfig> Cards { get; init; }
}

/// <summary>
/// Configuration for a single card in a CardsComponent.
/// </summary>
public sealed class CardsConfig
{
    /// <summary>
    /// Create the configuration for a card
    /// </summary>
    public CardsConfig(ImmutableArray<string> children)
    {
        Children = children.IsDefault ? [] : children;
    }

    [JsonConstructor]
    private CardsConfig(ImmutableArray<string>? jsonChildren)
    {
        Children = jsonChildren ?? [];
    }

    /// <summary>
    /// List of child component IDs that belong to this card.
    /// </summary>
    [JsonIgnore]
    public ImmutableArray<string> Children { get; }

    // "children" in JSON. Nullable, so that the JSON constructor can read null, which an ImmutableArray can't be.
    [JsonInclude]
    [JsonPropertyName("children")]
    internal ImmutableArray<string>? JsonChildren => Children;
}
