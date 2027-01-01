using Altinn.App.Core.Internal.Expressions;
using Altinn.App.Core.Models.Expressions;
using Altinn.App.Core.Models.Layout;

namespace Altinn.App.Core.Internal.Pdf.Content;

/// <summary>Reads the data that components are bound to.</summary>
internal static class ComponentValues
{
    /// <summary>The value the component binds to the name, or null when it is empty or not bound.</summary>
    public static async Task<string?> GetBound(ComponentContext context, string name = "simpleBinding") =>
        context.Component?.DataModelBindings.TryGetValue(name, out ModelBinding binding) is true
            ? await Get(binding, context)
            : null;

    public static async Task<string?> Get(ModelBinding binding, ComponentContext context)
    {
        object? value = await context.State.GetModelData(binding, context.DataElementIdentifier, context.RowIndices);
        return ExpressionValue.FromObject(value).ToStringForText() is { Length: > 0 } text ? text : null;
    }
}
