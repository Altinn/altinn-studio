using System.Globalization;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>
/// What kind of value a field of a data model holds, as its class says. The app reads and writes the form data as
/// JSON by the class, so a field is a property, named by its <c>JsonPropertyName</c> or <c>JsonProperty</c>, or by its
/// own name.
/// </summary>
internal sealed class DataModelFields(INamedTypeSymbol root)
{
    // Without the project, bind the model files together. Only the names of these framework types are needed.
    // A reference made from source keeps this independent of the runtime installed on the machine.
    private static readonly MetadataReference _framework = CSharpCompilation
        .Create(
            "ModelTypes",
            [
                CSharpSyntaxTree.ParseText(
                    """
                    namespace System {
                        public class Object {} public class ValueType {} public class Enum : ValueType {}
                        public class String {} public struct Boolean {} public struct Nullable<T> where T : struct {}
                        public struct Byte {} public struct SByte {} public struct Int16 {} public struct UInt16 {}
                        public struct Int32 {} public struct UInt32 {} public struct Int64 {} public struct UInt64 {}
                        public struct Single {} public struct Double {} public struct Decimal {}
                        public struct DateTime {} public struct Guid {}
                    }
                    namespace System.Collections.Generic {
                        public class List<T> {} public interface IList<T> {} public interface ICollection<T> {}
                    }
                    namespace System.Collections.ObjectModel { public class Collection<T> {} }
                    """
                ),
            ]
        )
        .ToMetadataReference();

    public static Compilation Compile(IEnumerable<CSharpSource> files) =>
        files.Select(file => file.Semantics?.Compilation).FirstOrDefault(compilation => compilation is not null)
        ?? CSharpCompilation.Create("Models", files.Select(file => file.Root.SyntaxTree), [_framework]);

    public static DataModelFields? Of(Compilation compilation, string className) =>
        compilation.Assembly.GetTypeByMetadataName(className) is { } type && Unambiguous(type)
            ? new DataModelFields(type)
            : null;

    private static bool Unambiguous(INamedTypeSymbol type) =>
        type.DeclaringSyntaxReferences.Length == 1
        || type.DeclaringSyntaxReferences.All(reference =>
            reference.GetSyntax() is TypeDeclarationSyntax declaration
            && declaration.Modifiers.Any(SyntaxKind.PartialKeyword)
        );

    public string? KindOf(string path, out bool unresolved) =>
        TypeOf(path, out unresolved)?.TrimEnd('?') switch
        {
            "string" => "string",
            "bool" => "boolean",
            "byte"
            or "sbyte"
            or "short"
            or "ushort"
            or "int"
            or "uint"
            or "long"
            or "ulong"
            or "float"
            or "double"
            or "decimal" => "number",
            _ => null,
        };

    // A path in a repeating group names the fields of each row without an index.
    public string? TypeOf(string path) => TypeOf(path, out _);

    private string? TypeOf(string path, out bool unresolved)
    {
        unresolved = false;
        ITypeSymbol type = root;
        var steps = path.Split('.');
        for (var index = 0; index < steps.Length; index++)
        {
            var segment = steps[index];
            var bracket = segment.IndexOf('[', StringComparison.Ordinal);
            var name = bracket >= 0 ? segment[..bracket] : segment;
            if (Property(type, name) is not { } property)
                return null;
            type = property.Type;
            if ((index < steps.Length - 1 || bracket >= 0) && ElementType(type) is { } element)
                type = element;
            if (FriendlyType(type) is null)
            {
                unresolved = true;
                return null;
            }
        }
        return FriendlyType(type);
    }

    /// <summary>
    /// Resolves how generated C# reads and writes a JSON path on a variable named <c>model</c>. Collection items are
    /// read with <c>ElementAtOrDefault</c>, and a path through a collection cannot be written.
    /// </summary>
    public ModelMember? MemberOf(string path)
    {
        ITypeSymbol type = root;
        var read = new StringBuilder("model");
        string? write = "model";

        var steps = path.Split('.');
        for (var index = 0; index < steps.Length; index++)
        {
            var segment = steps[index];
            var bracket = segment.IndexOf('[', StringComparison.Ordinal);
            var jsonName = bracket >= 0 ? segment[..bracket] : segment;
            if (Property(type, jsonName) is not { } property)
                return null;

            var propName = property.Name;
            var csharpName = SyntaxFacts.GetKeywordKind(propName) == SyntaxKind.None ? propName : "@" + propName;

            read.Append(index == 0 ? "." : "?.").Append(csharpName);
            if (write is not null)
                write = index == 0 ? $"model.{csharpName}" : $"({write} ??= new()).{csharpName}";

            var current = property.Type;
            if (bracket >= 0)
            {
                if (
                    ElementType(current) is not { } element
                    || !segment.EndsWith(']')
                    || !int.TryParse(
                        segment[(bracket + 1)..^1],
                        NumberStyles.Integer,
                        CultureInfo.InvariantCulture,
                        out var itemIndex
                    )
                )
                    return null;
                current = element;
                read.Append("?.ElementAtOrDefault(").Append(itemIndex).Append(')');
                write = null;
            }
            else if (ElementType(current) is not null)
            {
                return null;
            }

            type = current;
        }

        return FriendlyType(type) is { } friendly ? new ModelMember(read.ToString(), write, friendly) : null;
    }

    private static ITypeSymbol? ElementType(ITypeSymbol type) =>
        type switch
        {
            IArrayTypeSymbol array => array.ElementType,
            INamedTypeSymbol { TypeArguments: [var item] } list
                when list.OriginalDefinition.ToDisplayString()
                    is "System.Collections.Generic.List<T>"
                        or "System.Collections.Generic.IList<T>"
                        or "System.Collections.Generic.ICollection<T>"
                        or "System.Collections.ObjectModel.Collection<T>" => item,
            _ => null,
        };

    private string? FriendlyType(ITypeSymbol type)
    {
        if (type is not INamedTypeSymbol named || type.TypeKind == TypeKind.Error)
            return null;
        if (named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
            return FriendlyType(named.TypeArguments[0]) is { } inner ? inner + "?" : null;
        if (named.IsGenericType)
            return null;
        if (type.SpecialType == SpecialType.System_String)
            return "string?";
        if (type.SpecialType is >= SpecialType.System_Boolean and <= SpecialType.System_Double)
            return type.ToDisplayString();
        if (type.ToDisplayString() is "System.DateTime" or "System.Guid")
            return type.Name;
        if (
            !SymbolEqualityComparer.Default.Equals(type.ContainingAssembly, root.ContainingAssembly)
            || !Unambiguous(named)
        )
            return null;
        var name =
            named.ContainingType is null
            && SymbolEqualityComparer.Default.Equals(type.ContainingNamespace, root.ContainingNamespace)
                ? type.Name
                : type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        return type.IsValueType ? name : name + "?";
    }

    private static IPropertySymbol? Property(ITypeSymbol type, string name)
    {
        if (
            type is not INamedTypeSymbol named
            || !Unambiguous(named)
            || !named.Locations.Any(location => location.IsInSource)
        )
            return null;
        return type.GetMembers()
            .OfType<IPropertySymbol>()
            .FirstOrDefault(property =>
                property.Name == name
                || property.DeclaringSyntaxReferences.Any(reference =>
                    reference.GetSyntax() is PropertyDeclarationSyntax declaration
                    && JsonNames(declaration).Contains(name)
                )
            );
    }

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

    private static string? LastName(TypeSyntax type) =>
        type switch
        {
            SimpleNameSyntax simple => simple.Identifier.ValueText,
            QualifiedNameSyntax qualified => qualified.Right.Identifier.ValueText,
            AliasQualifiedNameSyntax alias => alias.Name.Identifier.ValueText,
            _ => null,
        };
}

/// <param name="Read">A null-safe C# expression for the value, such as <c>model.A?.B</c>.</param>
/// <param name="Write">An assignable C# target that creates missing parents, or <c>null</c>.</param>
/// <param name="Type">The friendly C# type name, such as <c>decimal?</c>.</param>
internal sealed record ModelMember(string Read, string? Write, string Type);
