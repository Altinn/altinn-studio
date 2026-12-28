using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using Altinn.App.Core.Models.Layout.Components.Base;

namespace Altinn.App.Core.Models.Layout.Components;

/// <summary>
/// This class represents multiple component types
/// </summary>
public sealed class TabsComponent : ReferenceComponent
{
    /// <summary>
    /// Parser for TabsComponent
    /// </summary>
    /// <param name="componentElement">The component in the layout</param>
    /// <param name="pageId">The page the component is on</param>
    /// <param name="layoutId">The layout folder of the page</param>
    /// <param name="tabs">The tabs from <see cref="ParseTabs"/></param>
    /// <param name="children">The components named in <paramref name="tabs"/>, in order</param>
    internal static TabsComponent Parse(
        JsonElement componentElement,
        string pageId,
        string layoutId,
        ImmutableArray<TabsConfig> tabs,
        ImmutableArray<BaseLayoutComponent> children
    )
    {
        return new TabsComponent()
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
            // TabsComponent properties
            Tabs = tabs,
            Children = children,
        };
    }

    /// <summary>
    /// Parse the "tabs" property, which names the children of the component.
    /// </summary>
    internal static ImmutableArray<TabsConfig> ParseTabs(JsonElement componentElement)
    {
        if (
            !componentElement.TryGetProperty("tabs", out JsonElement tabsElement)
            || tabsElement.ValueKind != JsonValueKind.Array
        )
        {
            throw new JsonException(
                $"{ParseType(componentElement)} component must have a \"tabs\" property of type array."
            );
        }

        return tabsElement.Deserialize<ImmutableArray<TabsConfig>>();
    }

    /// <summary>
    /// Configuration for the tabs in the TabsComponent.
    /// </summary>
    public required ImmutableArray<TabsConfig> Tabs { get; init; }
}

/// <summary>
/// Configuration for a single tab in a TabsComponent.
/// </summary>
public sealed class TabsConfig
{
    /// <summary>
    /// Create the configuration for a tab
    /// </summary>
    public TabsConfig(ImmutableArray<string> children)
    {
        Children = children.IsDefault ? [] : children;
    }

    [JsonConstructor]
    private TabsConfig(ImmutableArray<string>? jsonChildren)
    {
        Children = jsonChildren ?? [];
    }

    /// <summary>
    /// List of child component IDs that belong to this tab.
    /// </summary>
    [JsonIgnore]
    public ImmutableArray<string> Children { get; }

    // "children" in JSON. Nullable, so that the JSON constructor can read null, which an ImmutableArray can't be.
    [JsonInclude]
    [JsonPropertyName("children")]
    internal ImmutableArray<string>? JsonChildren => Children;
}
