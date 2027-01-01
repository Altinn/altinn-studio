using System.Text;

namespace Altinn.App.Analyzers.SourceTextGenerator;

internal static class GetterGenerator
{
    public static void Generate(StringBuilder builder, ModelPathNode rootNode)
    {
        if (rootNode.Properties.Count == 0)
        {
            builder.Append(
                """

                    /// <inheritdoc />
                    public object? Get(global::System.ReadOnlySpan<char> path) => null;

                """
            );
            return;
        }
        builder.Append(
            """

                /// <inheritdoc />
                public object? Get(global::System.ReadOnlySpan<char> path)
                {
                    if (path.IsEmpty)
                    {
                        return null;
                    }

                    return GetRecursive(_dataModel, path, 0);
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
            var itemAccessor = CollectionAccessorGenerator.GenerateAccessor(modelPathNode, "model", "literalIndex");
            var returnStatement =
                modelPathNode.Properties.Count == 0
                    ? $"return {itemAccessor};"
                    : $$"""
                        var item = {{itemAccessor}};
                                return GetRecursive(item, path, offset);
                        """;

            builder.Append(
                $$"""

                    private static object? GetRecursive(
                        {{modelPathNode.ListTypeWithNullable}} model,
                        global::System.ReadOnlySpan<char> path,
                        int literalIndex,
                        int offset
                    )
                    {
                        if (literalIndex == -1)
                        {
                            return model;
                        }

                        if (model is null || literalIndex < 0 || literalIndex >= model.Count)
                        {
                            return null;
                        }

                        {{returnStatement}}
                    }

                """
            );
        }
        if (modelPathNode.IsJsonValueType || !generatedTypes.Add(modelPathNode.TypeName))
        {
            // Do not generate recursive getters for primitive types, or types already generated
            return;
        }

        builder.Append(
            $$"""

                private static object? GetRecursive(
                    {{modelPathNode.TypeNameWithNullable}} model,
                    global::System.ReadOnlySpan<char> path,
                    int offset
                )
                {
                    if (model is null || offset == -1)
                    {
                        return model;
                    }

                    return ParseSegment(path, offset, out int nextOffset, out int literalIndex) switch
                    {

            """
        );
        foreach (
            var child in modelPathNode
                .Properties.Where(child => !child.IsLeftOutOfWrittenJson)
                .Concat(modelPathNode.CalculatedValues)
        )
        {
            builder.Append(
                child switch
                {
                    { ListType: not null } =>
                        $"            \"{child.JsonName}\" => GetRecursive(model.{child.CSharpName}, path, literalIndex, nextOffset),\n",
                    { Properties.Count: 0 } =>
                        $"            \"{child.JsonName}\" when nextOffset is -1 && literalIndex is -1 => model.{child.CSharpName},\n",
                    _ =>
                        $"            \"{child.JsonName}\" when literalIndex is -1 => GetRecursive(model.{child.CSharpName}, path, nextOffset),\n",
                }
            );
        }

        // Return null for unknown paths
        // Could be an exception when we have proper validation
        // Without the cast, C# finds one type for all values in a class that only has numbers, and turns them into doubles
        builder.Append(
            """
                        // _ => throw new global::Altinn.App.Core.Helpers.DataModel.DataModelException($"{path} is not a valid path."),
                        _ => (object?)null,
                    };
                }

            """
        );

        foreach (var child in modelPathNode.Properties)
        {
            GenerateRecursive(builder, child, generatedTypes);
        }
    }
}
