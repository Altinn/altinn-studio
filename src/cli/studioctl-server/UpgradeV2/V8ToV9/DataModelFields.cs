using System.Globalization;
using System.Text;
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

    /// <summary>
    /// The friendly C# type name for the field at a JSON path (such as <c>decimal?</c>, <c>int</c>, <c>string?</c>),
    /// or <c>null</c> when the path cannot be resolved. Fixed row indices like <c>items[0].amount</c> traverse the
    /// collection element type; a whole collection at the final segment is not unwrapped.
    /// </summary>
    public string? TypeOf(string path)
    {
        var type = _root;
        var steps = path.Split('.');
        for (var index = 0; index < steps.Length; index++)
        {
            var segment = steps[index];
            var bracket = segment.IndexOf('[', StringComparison.Ordinal);
            var name = bracket >= 0 ? segment[..bracket] : segment;
            if (type is null || Property(type, name) is not { } property)
                return null;
            var current = property.Type;
            var isLast = index == steps.Length - 1;
            if ((!isLast || bracket >= 0) && TryElementType(current, out var element))
                current = element;
            if (isLast)
                return FriendlyType(current);
            type = Declared(WithoutNullable(current), type);
        }
        return null;
    }

    /// <summary>
    /// Resolves how generated C# reads and writes a JSON path on a variable named <c>model</c>. Collection items are
    /// read with <c>ElementAtOrDefault</c>, and a path through a collection cannot be written.
    /// </summary>
    public ModelMember? MemberOf(string path)
    {
        var type = _root;
        var read = new StringBuilder("model");
        string? write = "model";
        TypeSyntax? finalType = null;
        var steps = path.Split('.');
        for (var index = 0; index < steps.Length; index++)
        {
            var segment = steps[index];
            var bracket = segment.IndexOf('[', StringComparison.Ordinal);
            var jsonName = bracket >= 0 ? segment[..bracket] : segment;
            if (type is null || Property(type, jsonName) is not { } property)
                return null;

            var propName = property.Identifier.ValueText;
            var csharpName = SyntaxFacts.GetKeywordKind(propName) == SyntaxKind.None ? propName : "@" + propName;
            var isLast = index == steps.Length - 1;
            read.Append(index == 0 ? "." : "?.").Append(csharpName);
            if (write is not null)
                write = index == 0 ? $"model.{csharpName}" : $"({write} ??= new()).{csharpName}";

            var current = property.Type;
            if (bracket >= 0)
            {
                if (
                    !TryElementType(current, out current)
                    || !segment.EndsWith(']')
                    || !int.TryParse(
                        segment[(bracket + 1)..^1],
                        NumberStyles.Integer,
                        CultureInfo.InvariantCulture,
                        out var itemIndex
                    )
                )
                    return null;
                read.Append("?.ElementAtOrDefault(").Append(itemIndex).Append(')');
                write = null;
            }
            else if (isLast && TryElementType(current, out _))
            {
                return null;
            }

            if (isLast)
                finalType = current;
            else
                type = Declared(WithoutNullable(current), type);
        }

        if (finalType is null || FriendlyType(finalType) is not { } friendly)
            return null;
        return new ModelMember(read.ToString(), write, friendly);
    }

    private static bool TryElementType(TypeSyntax type, out TypeSyntax element)
    {
        var unwrapped = WithoutNullable(type);
        if (
            unwrapped is GenericNameSyntax { TypeArgumentList.Arguments: [var item] } list
            && _collections.Contains(list.Identifier.ValueText)
        )
        {
            element = item;
            return true;
        }
        if (
            unwrapped
                is QualifiedNameSyntax { Right: GenericNameSyntax { TypeArgumentList.Arguments: [var qItem] } qList }
            && _collections.Contains(qList.Identifier.ValueText)
        )
        {
            element = qItem;
            return true;
        }
        if (unwrapped is ArrayTypeSyntax array)
        {
            element = array.ElementType;
            return true;
        }
        element = type;
        return false;
    }

    private string? FriendlyType(TypeSyntax written)
    {
        if (NullableInner(written) is { } nullableInner)
        {
            var inner = FriendlyType(nullableInner);
            if (inner is null)
                return null;
            return inner.EndsWith('?') ? inner : inner + "?";
        }

        if (written is PredefinedTypeSyntax predefined)
        {
            return predefined.Keyword.Kind() switch
            {
                SyntaxKind.StringKeyword => "string?",
                SyntaxKind.IntKeyword => "int",
                SyntaxKind.LongKeyword => "long",
                SyntaxKind.DecimalKeyword => "decimal",
                SyntaxKind.DoubleKeyword => "double",
                SyntaxKind.FloatKeyword => "float",
                SyntaxKind.BoolKeyword => "bool",
                SyntaxKind.ShortKeyword => "short",
                SyntaxKind.ByteKeyword => "byte",
                SyntaxKind.SByteKeyword => "sbyte",
                SyntaxKind.UShortKeyword => "ushort",
                SyntaxKind.UIntKeyword => "uint",
                SyntaxKind.ULongKeyword => "ulong",
                _ => null,
            };
        }

        if (LastName(written) is not { } name)
            return null;

        return name switch
        {
            "String" => "string?",
            "Int32" => "int",
            "Int64" => "long",
            "Decimal" => "decimal",
            "Double" => "double",
            "Single" => "float",
            "Boolean" => "bool",
            "Int16" => "short",
            "Byte" => "byte",
            "SByte" => "sbyte",
            "UInt16" => "ushort",
            "UInt32" => "uint",
            "UInt64" => "ulong",
            "DateTime" => "DateTime",
            "Guid" => "Guid",
            _ => IsValueType(written) ? name : name + "?",
        };
    }

    private bool IsValueType(TypeSyntax written)
    {
        if (LastName(written) is not { } name)
            return false;
        var candidates = _byName[name].ToList();
        return candidates.Count == 1 && candidates[0] is StructDeclarationSyntax;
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

    private static TypeSyntax? NullableInner(TypeSyntax type) =>
        type switch
        {
            NullableTypeSyntax nullable => nullable.ElementType,
            GenericNameSyntax { Identifier.ValueText: "Nullable", TypeArgumentList.Arguments: [var arg] } => arg,
            QualifiedNameSyntax
            {
                Right: GenericNameSyntax { Identifier.ValueText: "Nullable", TypeArgumentList.Arguments: [var arg] }
            } => arg,
            _ => null,
        };

    private static TypeSyntax WithoutNullable(TypeSyntax type) => NullableInner(type) ?? type;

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

/// <param name="Read">A null-safe C# expression for the value, such as <c>model.A?.B</c>.</param>
/// <param name="Write">An assignable C# target that creates missing parents, or <c>null</c>.</param>
/// <param name="Type">The friendly C# type name, such as <c>decimal?</c>.</param>
internal sealed record ModelMember(string Read, string? Write, string Type);
