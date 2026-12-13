using System.Collections.Generic;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// One forms component's <c>simpleBinding</c>. Both the string and the model-qualified
/// spelling occur in pages read by v8 and v9. Keep the declared field, including row indices,
/// and the original UTF-16 range of the binding. A consumer decides how to compare row paths.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record LayoutBinding(
    string Field,
    string? DataType,
    string? ComponentType,
    LayoutOptionSource? Options,
    LayoutQueryParameters QueryParameters,
    int Start,
    int End
)
{
    /// <summary>A binding without an explicit data type belongs to the layout's default model.</summary>
    public bool BindsToDefaultModel(string? defaultDataType) => DataType is null || DataType == defaultDataType;

    /// <summary>
    /// Reads a complete page, including nested and repeated bindings in document order.
    /// An unknown control bound to the same field can change which values the field accepts.
    /// The declarations outlive the JSON reader.
    /// </summary>
    public static ValueList<LayoutBinding> ReadAll(NanoJsonValue page)
    {
        var bindings = new List<LayoutBinding>();
        Visit(page, bindings);
        return [.. bindings];
    }

    private static void Visit(NanoJsonValue node, List<LayoutBinding> bindings)
    {
        if (node.Type == NanoJsonType.Object)
        {
            var binding = node.GetProperty("dataModelBindings").GetProperty("simpleBinding");
            var field = Text(binding) ?? Text(binding.GetProperty("field"));
            if (field is not null)
            {
                bindings.Add(
                    new LayoutBinding(
                        field,
                        Text(binding.GetProperty("dataType")),
                        Text(node.GetProperty("type")),
                        LayoutOptionSource.Read(node),
                        node.GetProperty("queryParameters") switch
                        {
                            { Type: NanoJsonType.Null or NanoJsonType.Undefined } => LayoutQueryParameters.Absent,
                            { Type: NanoJsonType.Object, Count: 0 } => LayoutQueryParameters.Empty,
                            _ => LayoutQueryParameters.Supplied,
                        },
                        binding.Start,
                        binding.End
                    )
                );
            }
            foreach (var property in node.EnumerateObject())
            {
                Visit(property.Value, bindings);
            }
        }
        else if (node.Type == NanoJsonType.Array)
        {
            foreach (var item in node.EnumerateArray())
            {
                Visit(item, bindings);
            }
        }
    }

    private static string? Text(NanoJsonValue value) => value.TryGetString(out var text) ? text : null;
}
