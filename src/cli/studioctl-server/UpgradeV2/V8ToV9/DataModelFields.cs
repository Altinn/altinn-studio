using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>
/// What kind of value a field of a data model holds, as its class says. The app reads and writes the form data as
/// JSON by the class, so a field is a property, named by its <c>JsonPropertyName</c> or <c>JsonProperty</c>, or by its
/// own name.
/// </summary>
/// <remarks>
/// A data model class is plain properties, so its syntax says all that is needed, and the project of the app is not.
/// A property whose type is not declared in the code of the app, or is declared there more than once by its name, has
/// no kind.
/// </remarks>
internal sealed class DataModelFields
{
    private static readonly HashSet<string> _collections = new(StringComparer.Ordinal)
    {
        "List",
        "IList",
        "ICollection",
        "Collection",
    };

    private readonly ILookup<string, TypeDeclarationSyntax> _byName;
    private readonly TypeDeclarationSyntax _root;

    private DataModelFields(ILookup<string, TypeDeclarationSyntax> byName, TypeDeclarationSyntax root)
    {
        _byName = byName;
        _root = root;
    }

    /// <summary>The fields of the class with a full name, or <c>null</c> when the code does not declare it once.</summary>
    public static DataModelFields? Of(IEnumerable<CompilationUnitSyntax> code, string className)
    {
        var types = code.SelectMany(file => file.DescendantNodes().OfType<TypeDeclarationSyntax>()).ToList();
        var root = types.Where(type => FullName(type) == className).Take(2).ToList();
        return root.Count == 1
            ? new DataModelFields(types.ToLookup(type => type.Identifier.ValueText, StringComparer.Ordinal), root[0])
            : null;
    }

    /// <summary>
    /// Whether the field at a path, such as <c>a.b.c</c>, holds a <c>string</c>, a <c>number</c> or a
    /// <c>boolean</c>, or <c>null</c> when it holds another kind or the class does not say. A step of the path through
    /// a list goes to the field of its items.
    /// </summary>
    public string? KindOf(string path)
    {
        var type = _root;
        var steps = path.Split('.');
        for (var index = 0; index < steps.Length; index++)
        {
            if (type is null || Property(type, steps[index]) is not { } property)
                return null;
            var written = WithoutNullable(property.Type);
            if (index == steps.Length - 1)
                return Kind(written);
            if (
                written is GenericNameSyntax { TypeArgumentList.Arguments: [var item] } list
                && _collections.Contains(list.Identifier.ValueText)
            )
                written = WithoutNullable(item);
            type = Declared(written, type);
        }
        return null;
    }

    // The first property the JSON names so, by an attribute or by its own name.
    private static PropertyDeclarationSyntax? Property(TypeDeclarationSyntax type, string name) =>
        type
            .Members.OfType<PropertyDeclarationSyntax>()
            .FirstOrDefault(property => property.Identifier.ValueText == name || JsonNames(property).Contains(name));

    private static IEnumerable<string> JsonNames(PropertyDeclarationSyntax property) =>
        property
            .AttributeLists.SelectMany(list => list.Attributes)
            .Where(attribute =>
                LastName(attribute.Name)
                    is "JsonPropertyName"
                        or "JsonPropertyNameAttribute"
                        or "JsonProperty"
                        or "JsonPropertyAttribute"
            )
            .Select(attribute =>
                attribute.ArgumentList?.Arguments.FirstOrDefault()
                    is {
                        NameEquals: null,
                        NameColon: null,
                        Expression: LiteralExpressionSyntax { Token.Value: string text },
                    }
                    ? text
                    : null
            )
            .OfType<string>();

    private TypeDeclarationSyntax? Declared(TypeSyntax written, TypeDeclarationSyntax from)
    {
        var name = LastName(written);
        if (name is null)
            return null;
        var candidates = _byName[name].ToList();
        if (candidates.Count == 1)
            return candidates[0];
        var near = candidates.Where(type => Namespace(type) == Namespace(from)).ToList();
        return near.Count == 1 ? near[0] : null;
    }

    private static string? Kind(TypeSyntax written) =>
        written switch
        {
            PredefinedTypeSyntax predefined => predefined.Keyword.Kind() switch
            {
                SyntaxKind.StringKeyword => "string",
                SyntaxKind.BoolKeyword => "boolean",
                SyntaxKind.ByteKeyword
                or SyntaxKind.SByteKeyword
                or SyntaxKind.ShortKeyword
                or SyntaxKind.UShortKeyword
                or SyntaxKind.IntKeyword
                or SyntaxKind.UIntKeyword
                or SyntaxKind.LongKeyword
                or SyntaxKind.ULongKeyword
                or SyntaxKind.FloatKeyword
                or SyntaxKind.DoubleKeyword
                or SyntaxKind.DecimalKeyword => "number",
                _ => null,
            },
            IdentifierNameSyntax or QualifiedNameSyntax => LastName(written) switch
            {
                "String" => "string",
                "Boolean" => "boolean",
                "Byte"
                or "SByte"
                or "Int16"
                or "UInt16"
                or "Int32"
                or "UInt32"
                or "Int64"
                or "UInt64"
                or "Single"
                or "Double"
                or "Decimal" => "number",
                _ => null,
            },
            _ => null,
        };

    private static TypeSyntax WithoutNullable(TypeSyntax type) =>
        type is NullableTypeSyntax nullable ? nullable.ElementType : type;

    private static string? LastName(TypeSyntax type) =>
        type switch
        {
            SimpleNameSyntax simple => simple.Identifier.ValueText,
            QualifiedNameSyntax qualified => qualified.Right.Identifier.ValueText,
            AliasQualifiedNameSyntax alias => alias.Name.Identifier.ValueText,
            _ => null,
        };

    private static string FullName(TypeDeclarationSyntax type)
    {
        var names = new List<string>();
        for (Microsoft.CodeAnalysis.SyntaxNode? node = type; node is not null; node = node.Parent)
        {
            if (node is BaseTypeDeclarationSyntax declared)
                names.Add(declared.Identifier.ValueText);
            else if (node is BaseNamespaceDeclarationSyntax space)
                names.Add(space.Name.ToString());
        }
        names.Reverse();
        return string.Join(".", names);
    }

    private static string Namespace(TypeDeclarationSyntax type) =>
        string.Join(
            ".",
            type.Ancestors().OfType<BaseNamespaceDeclarationSyntax>().Reverse().Select(space => space.Name.ToString())
        );
}
