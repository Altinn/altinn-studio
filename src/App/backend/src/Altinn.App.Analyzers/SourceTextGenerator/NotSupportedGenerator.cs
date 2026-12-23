using System.Text;

namespace Altinn.App.Analyzers.SourceTextGenerator;

/// <summary>
/// Helpers for the properties that the generated code does not support (ALTINNAPP0003). Paths into them throw, but
/// Copy and the AltinnRowId methods handle their values, which run on every request.
/// </summary>
internal static class NotSupportedGenerator
{
    public static void Generate(StringBuilder builder, ModelPathNode rootNode)
    {
        if (!rootNode.ContainsNotSupported())
        {
            return;
        }

        GeneratePropertyInfoFields(builder, rootNode, new HashSet<string>(StringComparer.Ordinal));
        builder.Append(
            """

                /// <summary>
                /// A deep copy of a value that the generated code does not support, through JSON as in the reflection wrapper
                /// </summary>
                private static T CopyThroughJson<T>(T value) =>
                    value is null
                        ? value
                        : global::System.Text.Json.JsonSerializer.Deserialize<T>(
                            global::System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(value)
                        )!;

                /// <summary>
                /// The AltinnRowIds in a value that the generated code does not support, set as the reflection wrapper does
                /// </summary>
                private static void SetAltinnRowIdsThroughReflection(object? value, bool initialize)
                {
                    // ObjectUtils sets the rows of a list or an array that is a property, and skips one it is given
                    var items = value as global::System.Collections.IList ?? new[] { value };
                    foreach (var item in items)
                    {
                        if (item is not null && initialize)
                        {
                            global::Altinn.App.Core.Helpers.ObjectUtils.InitializeAltinnRowId(item);
                        }
                        else if (item is not null)
                        {
                            global::Altinn.App.Core.Helpers.ObjectUtils.RemoveAltinnRowId(item);
                        }
                    }
                }


            """
        );
    }

    /// <summary>
    /// The static field with the <see cref="System.Reflection.PropertyInfo"/> of <paramref name="property"/> in
    /// <paramref name="parent"/>, for a property with an accessor that generated code cannot call
    /// </summary>
    public static string PropertyInfoField(ModelPathNode parent, ModelPathNode property) =>
        $"_property_{parent.Name}_{property.CSharpName}";

    private static void GeneratePropertyInfoFields(StringBuilder builder, ModelPathNode node, HashSet<string> types)
    {
        if (node.IsJsonValueType || !types.Add(node.TypeName))
        {
            return;
        }
        foreach (var property in node.Properties)
        {
            if (property.ReflectionTypeName is not null)
            {
                // The type that declares the property, as a PropertyInfo from a derived type has no private setter
                var field = PropertyInfoField(node, property);
                builder.Append(
                    $$"""

                        // csharpier-ignore
                        private static readonly global::System.Reflection.PropertyInfo {{field}} = typeof({{property.ReflectionTypeName}}).GetProperty("{{property.CSharpName}}", global::System.Reflection.BindingFlags.Instance | global::System.Reflection.BindingFlags.Public | global::System.Reflection.BindingFlags.NonPublic | global::System.Reflection.BindingFlags.DeclaredOnly)!;

                    """
                );
            }
            GeneratePropertyInfoFields(builder, property, types);
        }
    }
}
