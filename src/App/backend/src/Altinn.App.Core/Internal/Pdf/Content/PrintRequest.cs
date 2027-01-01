using System.Diagnostics;
using Altinn.App.Core.Models.Expressions;
using Altinn.App.Core.Models.Layout.Components.Base;

namespace Altinn.App.Core.Internal.Pdf.Content;

/// <summary>A component, and the layouts and data that it is in.</summary>
internal record PlacedComponent(ComponentContext Context, PrintScope Scope)
{
    public BaseComponent Component =>
        Context.Component ?? throw new UnreachableException("Only components are printed.");

    public ComponentType Type => ComponentTypes.Get(Component.Type);

    public T GetSettings<T>()
        where T : class => Scope.GetSettings<T>(Component);

    /// <summary>The value the component binds to the name, or null when it is empty or not bound.</summary>
    public Task<string?> GetBound(string name = "simpleBinding") => ComponentValues.GetBound(Context, name);
}

/// <summary>A component to print, and how.</summary>
internal sealed record PrintRequest(ComponentContext Context, PrintScope Scope, SummaryOptions Options)
    : PlacedComponent(Context, Scope)
{
    /// <summary>What the summary that it is in says about it.</summary>
    public SummaryOverride Overrides => Options.For(Component);

    /// <summary>Whether it is alone in a table cell, where the table has its label.</summary>
    public bool IsInCell { get; init; }

    /// <summary>Whether its own "hidden" only keeps it out of the open rows, and not out of the table.</summary>
    public bool IsHiddenOnlyInRows { get; init; }
}
