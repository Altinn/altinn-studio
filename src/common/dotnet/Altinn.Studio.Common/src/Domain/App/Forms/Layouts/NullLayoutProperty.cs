using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>A component property written as null where the frontend treats it as absent or as a visible override.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class NullLayoutProperty
{
    internal NullLayoutProperty(
        LayoutComponentEntry component,
        NanoJsonValue parent,
        NanoJsonProperty property,
        bool showsComponent
    )
    {
        Component = component;
        Parent = parent;
        Property = property;
        ShowsComponent = showsComponent;
    }

    internal LayoutComponentEntry Component { get; }
    internal NanoJsonValue Parent { get; }
    internal NanoJsonProperty Property { get; }

    /// <summary>A null hidden override shows a component even when its type is hidden.</summary>
    public bool ShowsComponent { get; }
}
