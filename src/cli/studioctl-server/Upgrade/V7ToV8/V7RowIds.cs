using Altinn.Studio.Cli.Upgrade.Forms;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.Cli.Upgrade.V7ToV8;

/// <summary>Rows in repeating groups have a stable id in v8. An unassigned id is omitted in both XML and JSON.</summary>
internal sealed class V7RowIds : IMigration
{
    public string Id => "csharp.v7RowIds";
    public string Name => "Row ids in data models";

    public void Define(MigrationBuilder migration)
    {
        var code = migration.Edits(V7Code.Files);
        migration.Runs(run =>
        {
            var files = run.Open(code);
            var names = CSharpNames.Of(files.Select(file => file.Root));
            foreach (var file in files)
            {
                if (!file.Path.Value.Contains("/models/", StringComparison.OrdinalIgnoreCase))
                    continue;
                var rows = file
                    .Root.DescendantNodes()
                    .OfType<PropertyDeclarationSyntax>()
                    .Select(p => Row(p.Type, file.Semantics, names))
                    .OfType<string>()
                    .ToHashSet(StringComparer.Ordinal);
                if (rows.Count == 0)
                    continue;
                var classes = file
                    .Root.DescendantNodes()
                    .OfType<ClassDeclarationSyntax>()
                    .Where(c =>
                        rows.Contains(
                            file.Semantics?.GetDeclaredSymbol(c, run.Token)?.ToDisplayString() ?? c.Identifier.ValueText
                        )
                        && !c
                            .Members.OfType<PropertyDeclarationSyntax>()
                            .Any(p => p.Identifier.ValueText == "AltinnRowId")
                    )
                    .ToList();
                if (classes.Count == 0)
                    continue;
                var imports = new SortedSet<string>(StringComparer.Ordinal);
                var root = file.Root.ReplaceNodes(
                    classes,
                    (original, current) =>
                    {
                        run.Report(
                            Finding.Changed(
                                "csharp.rowId",
                                $"Added AltinnRowId to {original.Identifier} in {file.Path}.",
                                [CSharpFile.At(file.Path, original, original.Identifier.ValueText)]
                            )
                        );
                        return current.WithMembers(
                            current.Members.InsertRange(0, Members(original, file.Semantics, names, imports))
                        );
                    }
                );
                file.Replace(UsingDirectives.Add(root, imports));
            }
        });
    }

    private static string? Row(TypeSyntax type, SemanticModel? semantics, CSharpNames names)
    {
        if (type is NullableTypeSyntax nullable)
            type = nullable.ElementType;
        if (
            (type is QualifiedNameSyntax qualifiedName ? qualifiedName.Right : type)
            is not GenericNameSyntax { Identifier.ValueText: "List", TypeArgumentList.Arguments: [NameSyntax item] }
        )
            return null;
        if (semantics is not null)
        {
            if (
                semantics.GetTypeInfo(type).Type is not INamedTypeSymbol list
                || list.OriginalDefinition.ToDisplayString() != "System.Collections.Generic.List<T>"
            )
                return null;
            return list.TypeArguments[0].ToDisplayString();
        }
        if (type is QualifiedNameSyntax qualified)
        {
            if (qualified.Left.ToString() is not ("System.Collections.Generic" or "global::System.Collections.Generic"))
                return null;
        }
        else if (names.Declares("List") || names.AliasesOther(type, "List", "System.Collections.Generic.List"))
            return null;
        return item.GetLastToken().ValueText;
    }

    private static IEnumerable<MemberDeclarationSyntax> Members(
        ClassDeclarationSyntax row,
        SemanticModel? semantics,
        CSharpNames names,
        ISet<string> imports
    )
    {
        string Written(string full)
        {
            var written = TypeName.Written(full, row, semantics, names, []);
            if (written.Import is { } @namespace)
                imports.Add(@namespace);
            return written.Name.ToString();
        }
        // An attribute without its suffix, unless the app has something of that shorter name, which the compiler
        // finds by it too.
        string Attribute(string full)
        {
            var simple = full[(full.LastIndexOf('.') + 1)..];
            var written = Written(full + "Attribute");
            return names.Declares(simple) || names.AliasesOther(row, simple, full + "Attribute")
                ? written
                : written[..^"Attribute".Length];
        }
        var xml = Attribute("System.Xml.Serialization.XmlAttribute");
        var json = Attribute("System.Text.Json.Serialization.JsonPropertyName");
        var ignore = Attribute("System.Text.Json.Serialization.JsonIgnore");
        var condition = Written("System.Text.Json.Serialization.JsonIgnoreCondition");
        var guid = Written("System.Guid");
        var line = UsingDirectives.NewLine(row);
        MemberDeclarationSyntax Member(string source) =>
            (
                SyntaxFactory.ParseMemberDeclaration(source.ReplaceLineEndings(line.ToString()))
                ?? throw new InvalidOperationException("Invalid row member.")
            ).WithTrailingTrivia(line, line);

        yield return Member(
            $$"""
                [{{xml}}("altinnRowId")]
                [{{json}}("altinnRowId")]
                [{{ignore}}(Condition = {{condition}}.WhenWritingDefault)]
                public {{guid}} AltinnRowId { get; set; }
            """
        );
        if (
            !row
                .Members.OfType<MethodDeclarationSyntax>()
                .Any(m =>
                    m.Identifier.ValueText == "ShouldSerializeAltinnRowId" && m.ParameterList.Parameters.Count == 0
                )
        )
            yield return Member(
                """
                    public bool ShouldSerializeAltinnRowId()
                    {
                        return AltinnRowId != default;
                    }
                """
            );
    }
}
