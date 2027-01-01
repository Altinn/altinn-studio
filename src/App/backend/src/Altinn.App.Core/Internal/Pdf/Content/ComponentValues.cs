using Altinn.App.Core.Features;
using Altinn.App.Core.Internal.Data;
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

    /// <summary>Whether the component is bound to a boolean that is false, and not to a text that says so.</summary>
    public static async Task<bool> IsFalse(ComponentContext context) =>
        context.Component?.DataModelBindings.TryGetValue("simpleBinding", out ModelBinding binding) is true
        && await context.State.GetModelData(binding, context.DataElementIdentifier, context.RowIndices) is false;

    public static async Task<string?> Get(ModelBinding binding, ComponentContext context)
    {
        object? value = await context.State.GetModelData(binding, context.DataElementIdentifier, context.RowIndices);
        return ExpressionValue.FromObject(value).ToStringForText() is { Length: > 0 } text ? text : null;
    }

    /// <summary>The same component, seen from each row of a list it reads.</summary>
    public static async Task<List<ComponentContext>> GetRows(ModelBinding list, ComponentContext context)
    {
        if (context.DataElementIdentifier is not { } defaultDataElement)
        {
            return [];
        }

        int[] around = context.State.GetRowIndicesAround(list, context, out _);
        IFormDataWrapper? data = await context.DataAccessor.GetFormDataWrapper(list, defaultDataElement);
        int count = data?.GetRowCount(list.Field, around) ?? 0;
        return
        [
            .. Enumerable
                .Range(0, count)
                .Select(index => new ComponentContext(
                    context.DataAccessor,
                    context.Component,
                    [.. around, index],
                    defaultDataElement
                )),
        ];
    }
}
