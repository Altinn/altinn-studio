using System.Text;

namespace Altinn.App.Analyzers.SourceTextGenerator;

internal static class RemoveGenerator
{
    public static void Generate(StringBuilder builder, ModelPathNode rootNode)
    {
        if (rootNode.Properties.Count == 0)
        {
            builder.Append(
                """

                    /// <inheritdoc />
                    public void RemoveField(global::System.ReadOnlySpan<char> path) { }

                """
            );
            return;
        }
        builder.Append(
            """

                /// <inheritdoc />
                public void RemoveField(global::System.ReadOnlySpan<char> path)
                {
                    if (path.IsEmpty)
                    {
                        return;
                    }

                    RemoveRecursive(_dataModel, path, 0);
                }

            """
        );

        GenerateRecursive(builder, rootNode, new HashSet<string>(StringComparer.Ordinal));
    }

    private static void GenerateRecursive(
        StringBuilder builder,
        ModelPathNode modelPathNode,
        HashSet<string> generatedTypes
    )
    {
        if (modelPathNode.ListType != null && generatedTypes.Add(modelPathNode.ListType))
        {
            builder.Append(
                $$"""

                    private static void RemoveRecursive(
                        {{modelPathNode.ListTypeWithNullable}} model,
                        global::System.ReadOnlySpan<char> path,
                        int offset,
                        int index
                    )
                    {
                        if (model is null)
                        {
                            return;
                        }
                        if (index < 0 || index >= model.Count)
                        {
                            return;
                        }
                        if (offset == -1)
                        {
                """
            );
            builder.Append("\n");
            if (modelPathNode.IsIndexableList)
            {
                builder.Append(
                    """
                                model.RemoveAt(index);
                            }
                    """
                );
            }
            else
            {
                builder.Append(
                    """
                                return;
                            }
                    """
                );
            }
            if (modelPathNode.Properties.Count > 0)
            {
                // Don't recurs into primitives (classes with no properties)
                var itemAccessor = CollectionAccessorGenerator.GenerateAccessor(modelPathNode, "model", "index");
                builder.Append(
                    $$"""

                            else
                            {
                                var item = {{itemAccessor}};
                                RemoveRecursive(item, path, offset);
                            }
                    """
                );
            }
            builder.Append(
                """

                    }

                """
            );
        }
        if (modelPathNode.Properties.Count == 0)
        {
            // Do not generate for primitive types
            return;
        }

        if (!generatedTypes.Add(modelPathNode.TypeName))
        {
            // Do not generate the same type twice
            return;
        }
        builder.Append(
            $$"""

                private static void RemoveRecursive(
                    {{modelPathNode.TypeName}}? model,
                    global::System.ReadOnlySpan<char> path,
                    int offset
                )
                {
                    if (model is null)
                    {
                        return;
                    }
                    switch (ParseSegment(path, offset, out int nextOffset, out int literalIndex))
                    {

            """
        );
        foreach (var child in modelPathNode.Properties)
        {
            if (child.IsAltinnRowId())
            {
                // altinnRowId isn't nullable, and it is set on its own schedule.
                continue;
            }

            var defaultValue = modelPathNode.DefaultValueOf(child);
            if (defaultValue == "default")
            {
                builder.Append(
                    $"""
                                case "{child.JsonName}" when (nextOffset is -1) && (literalIndex is -1):
                                    model.{child.CSharpName} = default;
                                    break;

                    """
                );
            }
            else
            {
                // A field that cannot hold null gets the value it has in a new object, as when JSON without it is
                // deserialized. The block lets csharpier-ignore apply, as type names can be longer than the line width.
                builder.Append(
                    $$"""
                                case "{{child.JsonName}}" when (nextOffset is -1) && (literalIndex is -1):
                                {
                                    // csharpier-ignore
                                    model.{{child.CSharpName}} = {{defaultValue}};
                                    break;
                                }

                    """
                );
            }
            if (child.ListType is not null)
            {
                builder.Append(
                    $"""
                                case "{child.JsonName}":
                                    RemoveRecursive(model.{child.CSharpName}, path, nextOffset, literalIndex);
                                    break;

                    """
                );
            }
            else if (child.Properties.Count != 0)
            {
                builder.Append(
                    $"""
                                case "{child.JsonName}":
                                    RemoveRecursive(model.{child.CSharpName}, path, nextOffset);
                                    break;

                    """
                );
            }
        }

        builder.Append(
            """
                        default:
                            // throw new ArgumentException("{path} is not a valid path.");
                            return;
                    }
                }

            """
        );

        foreach (var child in modelPathNode.Properties)
        {
            GenerateRecursive(builder, child, generatedTypes);
        }
    }
}
