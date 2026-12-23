using System.Text;

namespace Altinn.App.Analyzers.SourceTextGenerator;

internal static class AltinnRowIdsGenerator
{
    public static void Generate(StringBuilder builder, ModelPathNode rootNode)
    {
        var property = GetListProperties(rootNode);
        if (property?.Children is not { Count: > 0 })
        {
            builder.Append(
                """

                    /// <inheritdoc />
                    public void RemoveAltinnRowIds() { }

                    /// <inheritdoc />
                    public void InitializeAltinnRowIds() { }

                """
            );

            return;
        }
        builder.Append(
            """

                /// <inheritdoc />
                public void RemoveAltinnRowIds()
                {
                    SetAltinnRowIds(_dataModel, initialize: false);
                }

                /// <inheritdoc />
                public void InitializeAltinnRowIds()
                {
                    SetAltinnRowIds(_dataModel, initialize: true);
                }

            """
        );

        GenerateSetAltinnRowIds(builder, property, []);
    }

    private static void GenerateSetAltinnRowIds(
        StringBuilder builder,
        PropertyWithListChildren property,
        HashSet<string> classes
    )
    {
        if (!classes.Add(property.Node.TypeName))
        {
            return;
        }
        builder.Append(
            $$"""

                private static void SetAltinnRowIds(
                    {{property.Node.TypeName}} dataModel,
                    bool initialize
                )
                {

            """
        );

        foreach (var child in property.Children)
        {
            if (child.Node.IsNotSupported)
            {
                // The generated code does not read the value, so reflection does, as in the reflection wrapper
                var value = child.Node.ReflectionTypeName is null
                    ? $"dataModel.{child.Node.CSharpName}"
                    : $"{NotSupportedGenerator.PropertyInfoField(property.Node, child.Node)}.GetValue(dataModel)";
                // The block lets csharpier-ignore apply, as type names can be longer than the line width
                builder.Append(
                    $$"""
                            {
                                // csharpier-ignore
                                SetAltinnRowIdsThroughReflection({{value}}, initialize);
                            }

                    """
                );
            }
            else if (child.IsRowId)
            {
                builder.Append(
                    $$"""
                            if (!initialize)
                            {
                                dataModel.{{child.Node.CSharpName}} = global::System.Guid.Empty;
                            }
                            else if (dataModel.{{child.Node.CSharpName}} == global::System.Guid.Empty)
                            {
                                dataModel.{{child.Node.CSharpName}} = global::System.Guid.NewGuid();
                            }

                    """
                );
            }
            else if (child.Node.ListType is null)
            {
                builder.Append(
                    $$"""
                            if (dataModel.{{child.Node.CSharpName}} is not null)
                            {
                                SetAltinnRowIds(dataModel.{{child.Node.CSharpName}}, initialize);
                            }

                    """
                );
            }
            else
            {
                builder.Append(
                    $$"""
                            if (dataModel.{{child.Node.CSharpName}} is not null)
                            {
                                foreach (var item in dataModel.{{child.Node.CSharpName}})
                                {
                                    if (item is not null)
                                    {
                                        SetAltinnRowIds(item, initialize);
                                    }
                                }
                            }

                    """
                );
            }
        }
        builder.Append(
            """
                }

            """
        );

        foreach (var child in property.Children)
        {
            if (!child.IsRowId && !child.Node.IsNotSupported)
                GenerateSetAltinnRowIds(builder, child, classes);
        }
    }

    private sealed record PropertyWithListChildren(
        ModelPathNode Node,
        List<PropertyWithListChildren> Children,
        bool IsRowId
    );

    private static PropertyWithListChildren? GetListProperties(ModelPathNode node)
    {
        var children = node.Properties.Select(GetListProperties).OfType<PropertyWithListChildren>().ToList();
        var isAltinnRowId = node.IsAltinnRowId();
        // A property that is not supported may hold rows with an AltinnRowId
        if (children.Count == 0 && !isAltinnRowId && !node.IsNotSupported)
        {
            return null;
        }

        return new PropertyWithListChildren(node, children, isAltinnRowId);
    }
}
