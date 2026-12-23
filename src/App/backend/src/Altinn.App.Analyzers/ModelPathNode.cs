using System.Diagnostics;
using Altinn.App.Analyzers.Utils;

namespace Altinn.App.Analyzers;

/// <summary>
/// Node used to represent the shape of a model for the purpose of generating code.
/// Somewhat similar to a JSON schema.
/// </summary>
[DebuggerDisplay("{_debugDisplayString}")]
public record ModelPathNode
{
    /// <summary>
    /// Initializes a new instance of the <see cref="ModelPathNode"/> class.
    /// </summary>
    public ModelPathNode(
        string cSharpName,
        string jsonName,
        string typeName,
        bool isNullable,
        ModelPathNode[]? properties = null,
        string? listType = null,
        bool isNullableList = false,
        bool isIndexableList = true,
        bool isNonNullableValueType = false,
        bool hasInitialValue = false,
        bool isArray = false
    )
    {
        IsArray = isArray;
        IsNonNullableValueType = isNonNullableValueType;
        HasInitialValue = hasInitialValue;
        CSharpName = cSharpName;
        JsonName = jsonName;
        ListType = listType;
        IsNullableList = isNullableList;
        IsIndexableList = isIndexableList;
        TypeName = typeName;
        IsNullable = isNullable;
        IsJsonValueType = properties is null;
        Properties = properties ?? [];
    }

    /// <summary>
    /// A property that the generated code does not read into the model tree (ALTINNAPP0003). Paths into it throw
    /// <see cref="NotSupportedException"/> with <paramref name="notSupportedMessage"/>, and Copy and the AltinnRowId
    /// methods handle its value as a whole.
    /// </summary>
    /// <remarks>
    /// <paramref name="typeName"/> is the declared type of the property, without the nullable annotation.
    /// <paramref name="reflectionTypeName"/> is the type that declares the property, when generated code cannot call
    /// one of its accessors and reads and writes it through reflection.
    /// </remarks>
    public static ModelPathNode NotSupported(
        string cSharpName,
        string jsonName,
        string typeName,
        bool isNullable,
        string notSupportedMessage,
        string? reflectionTypeName
    ) =>
        new(cSharpName, jsonName, typeName, isNullable)
        {
            NotSupportedMessage = notSupportedMessage,
            ReflectionTypeName = reflectionTypeName,
        };

    /// <summary>
    /// Why the generated code does not support this property, as the message of the exception that paths into it
    /// throw. Null for a supported property.
    /// </summary>
    public string? NotSupportedMessage { get; private init; }

    public bool IsNotSupported => NotSupportedMessage is not null;

    /// <summary>
    /// For a property that is not supported: the type that declares it, when generated code reads and writes it
    /// through reflection, because it cannot call one of its accessors
    /// </summary>
    public string? ReflectionTypeName { get; private init; }

    /// <summary>
    /// An expression that throws the exception for a path into this property, which is not supported, laid out as
    /// csharpier does for a line that starts with <paramref name="indent"/>
    /// </summary>
    public string ThrowNotSupported(string indent) =>
        $"throw new global::System.NotSupportedException(\n{indent}    \""
        + NotSupportedMessage?.Replace("\\", "\\\\").Replace("\"", "\\\"")
        + $"\"\n{indent})";

    /// <summary>
    /// Whether this node or a node under it is a property that is not supported
    /// </summary>
    public bool ContainsNotSupported() => ContainsNotSupported(new HashSet<string>(StringComparer.Ordinal));

    private bool ContainsNotSupported(HashSet<string> visitedTypes) =>
        IsNotSupported
        || (visitedTypes.Add(TypeName) && Properties.Any(property => property.ContainsNotSupported(visitedTypes)));

    /// <summary>
    /// The full type name with safe characters for C# identifier name
    /// </summary>
    public string Name =>
        TypeName
            .Replace('+', '_')
            .Replace('.', '_')
            .Replace('<', '_')
            .Replace('>', '_')
            .Replace("?", "")
            .Replace("global::", "");

    /// <summary>
    /// The fully qualified type name, excluding nullable annotations and the "global::" prefix.
    /// </summary>
    public string FullName => TypeName.Replace("?", "").Replace("global::", "");

    /// <summary>
    /// The name used in json to access this property. The [JsonPropertyName("")] value.
    /// </summary>
    public string JsonName { get; }

    /// <summary>
    /// The name used in C# to access this property. Used for direct access in source generated code.
    /// </summary>
    public string CSharpName { get; }

    /// <summary>
    /// The FullName for the type of the property or element of list including global::.
    /// </summary>
    public string TypeName { get; }

    public bool IsNullable { get; }

    public string TypeNameWithNullable => IsNullable ? $"{TypeName}?" : TypeName;

    /// <summary>
    /// If this is a list property, this is the type of the list. (eg System.Collections.Generic.List)
    /// </summary>
    /// <remarks>
    /// We assume this is a subtype of <see cref="ICollection{T}"/>
    /// </remarks>
    public string? ListType { get; }
    public bool IsNullableList { get; }
    public bool IsIndexableList { get; }

    public string? ListTypeWithNullable => IsNullableList ? $"{ListType}?" : ListType;

    /// <summary>
    /// The list is an array (<see cref="ListType"/> is <c>T[]</c>), which cannot add or remove rows in place, so
    /// generated code replaces it with a new array
    /// </summary>
    public bool IsArray { get; }

    /// <summary>
    /// The property that holds the number of rows in the list
    /// </summary>
    public string CountProperty => IsArray ? "Length" : "Count";

    /// <summary>
    /// A property that is a value type, such as int or bool, and not Nullable&lt;T&gt;, so it cannot hold null
    /// </summary>
    public bool IsNonNullableValueType { get; }

    /// <summary>
    /// A non-nullable value type property that may not be default in a new object of its class, because the property
    /// has an initializer or custom accessors, or the class has a constructor. Generated code can create the class.
    /// </summary>
    public bool HasInitialValue { get; }

    /// <summary>
    /// The value an empty <paramref name="child"/> of this type gets, such as when null is set or the property is
    /// removed: the value it has in a new object, as when JSON without the property is deserialized. That includes
    /// the value of a property initializer.
    /// </summary>
    public string DefaultValueOf(ModelPathNode child) =>
        child.HasInitialValue ? $"new {TypeName}().{child.CSharpName}" : "default";

    /// <summary>
    /// Indicates whether the type represented by this node is to be treated as primitive immutable value.
    /// </summary>
    public bool IsJsonValueType { get; }

    /// <summary>
    /// The sub properties of this node.
    /// </summary>
    [DebuggerBrowsable(DebuggerBrowsableState.RootHidden)]
    public EquatableArray<ModelPathNode> Properties { get; init; }

    private string _debugDisplayString =>
        $"{JsonName}{(ListType is null ? "" : "[]")} with {Properties.Count} children";

    /// <summary>
    /// Whether this node or a node under it is an array
    /// </summary>
    public bool ContainsArray() => ContainsArray(new HashSet<string>(StringComparer.Ordinal));

    private bool ContainsArray(HashSet<string> visitedTypes) =>
        IsArray || (visitedTypes.Add(TypeName) && Properties.Any(property => property.ContainsArray(visitedTypes)));

    /// <summary>
    /// Determines whether the current node represents an AltinnRowId.
    /// </summary>
    public bool IsAltinnRowId()
    {
        return this is { JsonName: "altinnRowId", CSharpName: "AltinnRowId", TypeName: "global::System.Guid" };
    }

    public bool IsCSharpValueType()
    {
        return TypeName switch
        {
            "global::System.Guid" => true,
            "global::System.DateTime" => true,
            "global::System.DateTimeOffset" => true,
            "global::System.TimeSpan" => true,
            "global::System.DateOnly" => true,
            "global::System.TimeOnly" => true,
            "global::System.Int32" => true,
            "global::System.Int64" => true,
            "global::System.UInt32" => true,
            "global::System.UInt64" => true,
            "global::System.Single" => true,
            "global::System.Double" => true,
            "global::System.Decimal" => true,
            "global::System.Boolean" => true,
            "global::System.Char" => true,
            "global::System.Byte" => true,
            "global::System.SByte" => true,
            "global::System.Int16" => true,
            "global::System.UInt16" => true,
            "int" => true,
            "long" => true,
            "uint" => true,
            "ulong" => true,
            "float" => true,
            "double" => true,
            "decimal" => true,
            "bool" => true,
            "char" => true,
            "byte" => true,
            "sbyte" => true,
            "short" => true,
            "ushort" => true,
            _ => false,
        };
    }
};
