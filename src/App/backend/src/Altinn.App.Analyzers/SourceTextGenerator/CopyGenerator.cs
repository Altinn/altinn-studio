using System.Text;

namespace Altinn.App.Analyzers.SourceTextGenerator;

internal static class CopyGenerator
{
    public static void Generate(StringBuilder builder, ModelPathNode rootNode, string generatedWrapperClassName)
    {
        builder.Append(
            $$"""

                /// <inheritdoc />
                public global::Altinn.App.Core.Internal.Data.IFormDataWrapper Copy()
                {
                    return new {{generatedWrapperClassName}}(
                        CopyRecursive(_dataModel),
                        DataType,
                        DataElement
                    );
                }

            """
        );

        GenerateCopyRecursive(builder, rootNode, []);
    }

    private static void GenerateCopyRecursive(StringBuilder builder, ModelPathNode node, HashSet<string> classNames)
    {
        if (node.ListType is not null && classNames.Add(node.ListType))
        {
            GenerateCopyList(builder, node);
        }
        if (!classNames.Add(node.TypeName))
        {
            // Ignore repeated types
            return;
        }

        if (node.IsJsonValueType)
        {
            // Copy of value types is an assignment and is handled in the list copy method
            return;
        }
        builder.Append(
            $$"""

                [return: global::System.Diagnostics.CodeAnalysis.NotNullIfNotNull("data")]
                private static {{node.TypeName}}? CopyRecursive(
                    {{node.TypeName}}? data
                )
                {
                    if (data is null)
                    {
                        return null;
                    }


            """
        );
        if (node.Properties.Count == 0)
        {
            // A class with no properties prints prettier without an empty initializer list
            builder.Append("        return new();\n    }\n");
        }
        else
        {
            builder.Append(
                """
                        return new()
                        {
                            // Initialize properties

                """
            );
            foreach (var property in node.Properties)
            {
                builder.Append(
                    property switch
                    {
                        { ListType: not null } =>
                            $"            {property.CSharpName} = CopyRecursive(data.{property.CSharpName}),\n",
                        // An array can change in place, so the copy gets its own, as with the copy through JSON
                        { Properties.Count: 0, TypeName: "byte[]" } =>
                            $"            {property.CSharpName} = (byte[])data.{property.CSharpName}?.Clone()!,\n",
                        { Properties.Count: 0 } => $"            {property.CSharpName} = data.{property.CSharpName},\n",
                        _ => $"            {property.CSharpName} = CopyRecursive(data.{property.CSharpName}),\n",
                    }
                );
            }

            builder.Append("        };\n    }\n");
        }

        foreach (var recursiveChild in node.Properties.Where(c => c.ListType is not null || !c.IsJsonValueType))
        {
            GenerateCopyRecursive(builder, recursiveChild, classNames);
        }
    }

    private static void GenerateCopyList(StringBuilder builder, ModelPathNode node)
    {
        if (node.IsArray)
        {
            GenerateCopyArray(builder, node);
            return;
        }
        builder.Append(
            $$"""

                [return: global::System.Diagnostics.CodeAnalysis.NotNullIfNotNull("list")]
                private static {{node.ListTypeWithNullable}} CopyRecursive(
                    {{node.ListTypeWithNullable}} list
                )
                {
                    if (list is null)
                    {
                        return null!;
                    }
                    // csharpier-ignore
                    {{node.ListType}} result = new (list.Count);

                    foreach (var item in list)
                    {
                        result.Add({{CopyListItem(node)}});
                    }

                    return result;
                }

            """
        );
    }

    private static void GenerateCopyArray(StringBuilder builder, ModelPathNode node)
    {
        // Items that are values are copied with the array, and objects are copied one by one
        var body = node.IsJsonValueType
            ? $"return ({node.ListType})list.Clone();"
            : $$"""
                var result = ({{node.ListType}})list.Clone();
                        for (int i = 0; i < result.Length; i++)
                        {
                            result[i] = CopyRecursive(result[i]);
                        }
                        return result;
                """;
        // The signature fits on one line with a short type name, so csharpier-ignore keeps the same layout for all
        builder.Append(
            $$"""

                [return: global::System.Diagnostics.CodeAnalysis.NotNullIfNotNull("list")]
                // csharpier-ignore
                private static {{node.ListTypeWithNullable}} CopyRecursive(
                    {{node.ListTypeWithNullable}} list
                )
                {
                    if (list is null)
                    {
                        return null!;
                    }
                    {{body}}
                }

            """
        );
    }

    private static string CopyListItem(ModelPathNode node) =>
        node switch
        {
            // An array can change in place, so the copy gets its own, as for a byte[] property
            { Properties.Count: 0, TypeName: "byte[]" } => "(byte[])item?.Clone()!",
            { IsJsonValueType: true } => "item",
            _ => "CopyRecursive(item)",
        };
}
