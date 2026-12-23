using Altinn.App.Analyzers.Utils;

namespace Altinn.App.Analyzers.SourceTextGenerator;

public static class SourceReaderUtils
{
    public static (ITypeSymbol UnwrappedSymbol, bool IsNullable) UnwrapNullable(ITypeSymbol symbol)
    {
        if (
            symbol is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } namedTypeSymbol
        )
        {
            return (namedTypeSymbol.TypeArguments[0], true);
        }
        if (symbol.NullableAnnotation == NullableAnnotation.Annotated)
        {
            return (symbol.WithNullableAnnotation(NullableAnnotation.NotAnnotated), true);
        }

        return (symbol, false);
    }

    public static string? GetJsonName(IPropertySymbol symbol)
    {
        foreach (var attributeData in symbol.GetAttributes())
        {
            if (
                attributeData.AttributeClass is { Name: "JsonPropertyNameAttribute" } attr
                && attr.ContainingNamespace?.ToDisplayString() == "System.Text.Json.Serialization"
            )
            {
                var args = attributeData.ConstructorArguments;
                if (args.Length == 1 && args[0].Value is string jsonName)
                {
                    return jsonName;
                }
            }
        }

        return null;
    }

    private static readonly SymbolDisplayFormat _format = new(
        globalNamespaceStyle: SymbolDisplayGlobalNamespaceStyle.Included,
        typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypesAndNamespaces,
        genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters,
        miscellaneousOptions: SymbolDisplayMiscellaneousOptions.UseSpecialTypes
            | SymbolDisplayMiscellaneousOptions.EscapeKeywordIdentifiers
            | SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier
    );

    public static string TypeSymbolToString(ITypeSymbol typeSymbol)
    {
        return typeSymbol.ToDisplayString(_format);
    }

    internal record PropertyTypeInfo(
        ITypeSymbol PropertyType,
        bool IsNullable,
        ITypeSymbol? PropertyCollectionType,
        bool IsNullableCollection,
        bool IsIndexableCollection,
        bool IsArray = false
    )
    {
        public string PropertyTypeString => TypeSymbolToString(PropertyType);
        public string? PropertyCollectionTypeString =>
            PropertyCollectionType is null ? null : TypeSymbolToString(PropertyCollectionType);
    };

    internal record CollectionTypeSymbols(INamedTypeSymbol ICollectionOfT, INamedTypeSymbol IListOfT);

    internal static CollectionTypeSymbols? GetCollectionTypeSymbols(Compilation compilation)
    {
        var iCollectionOfT = compilation.GetBestTypeByMetadataName(typeof(ICollection<>));
        var iListOfT = compilation.GetBestTypeByMetadataName(typeof(IList<>));

        return iCollectionOfT is null || iListOfT is null ? null : new CollectionTypeSymbols(iCollectionOfT, iListOfT);
    }

    /// <summary>
    /// Reads the type of a property into the tree. When the generated code can't handle the type,
    /// <c>notSupportedReason</c> says why, so the caller can report it, instead of an exception.
    /// </summary>
    internal static PropertyTypeInfo GetTypeFromProperty(
        ITypeSymbol propertyTypeSymbol,
        CollectionTypeSymbols? collectionTypeSymbols,
        out string? notSupportedReason
    )
    {
        notSupportedReason = null;
        var (unwrappedTypeSymbol, isNullable) = UnwrapNullable(propertyTypeSymbol);

        switch (unwrappedTypeSymbol)
        {
            case INamedTypeSymbol { Arity: 1 } namedTypeSymbol:
                if (collectionTypeSymbols is not { } symbols)
                {
                    break;
                }

                var collectionTypeSymbol = GetGenericTypeOrInterface(namedTypeSymbol, symbols.ICollectionOfT);

                if (collectionTypeSymbol is not null)
                {
                    var (collectionValueProperty, isValueNullable) = UnwrapNullable(
                        collectionTypeSymbol.TypeArguments[0]
                    );
                    if (
                        (collectionValueProperty is IArrayTypeSymbol itemArray && !IsByteArray(itemArray))
                        || IsCollection(collectionValueProperty, symbols)
                    )
                    {
                        // The model tree has no node for a collection in a collection
                        notSupportedReason = ArrayNotSupported(unwrappedTypeSymbol);
                        break;
                    }
                    return new PropertyTypeInfo(
                        PropertyType: collectionValueProperty,
                        IsNullable: isValueNullable,
                        PropertyCollectionType: unwrappedTypeSymbol,
                        IsNullableCollection: isNullable,
                        IsIndexableCollection: GetGenericTypeOrInterface(namedTypeSymbol, symbols.IListOfT) is not null
                    );
                }

                break;
            // System.Text.Json and XmlSerializer store byte[] as one base64 string, so it is a value, not a list
            case IArrayTypeSymbol arrayTypeSymbol when IsByteArray(arrayTypeSymbol):
                break;
            // An array is an indexable collection like List<T>. Adding and removing rows replaces it with a new one.
            case IArrayTypeSymbol { Rank: 1 } arrayTypeSymbol:
            {
                var (elementType, isElementNullable) = UnwrapNullable(arrayTypeSymbol.ElementType);
                if (
                    elementType is IArrayTypeSymbol
                    || (collectionTypeSymbols is not null && IsCollection(elementType, collectionTypeSymbols))
                )
                {
                    // The model tree has no node for a collection in a collection
                    notSupportedReason = ArrayNotSupported(arrayTypeSymbol);
                    break;
                }
                return new PropertyTypeInfo(
                    PropertyType: elementType,
                    IsNullable: isElementNullable,
                    PropertyCollectionType: unwrappedTypeSymbol,
                    IsNullableCollection: isNullable,
                    IsIndexableCollection: true,
                    IsArray: true
                );
            }
            case IArrayTypeSymbol arrayTypeSymbol:
                notSupportedReason = ArrayNotSupported(arrayTypeSymbol);
                break;
        }

        return new PropertyTypeInfo(unwrappedTypeSymbol, isNullable, null, false, false);
    }

    private static bool IsByteArray(IArrayTypeSymbol arrayTypeSymbol) =>
        arrayTypeSymbol is { Rank: 1, ElementType.SpecialType: SpecialType.System_Byte };

    /// <summary>
    /// A list or another collection, which the model tree cannot hold as the item of a collection
    /// </summary>
    private static bool IsCollection(ITypeSymbol typeSymbol, CollectionTypeSymbols symbols) =>
        typeSymbol is INamedTypeSymbol namedTypeSymbol
        && GetGenericTypeOrInterface(namedTypeSymbol, symbols.ICollectionOfT) is not null;

    private static string ArrayNotSupported(ITypeSymbol typeSymbol) =>
        (
            $"Multi-dimensional arrays, and arrays or lists in an array or a list, are not supported (a byte[] in a list is). Type: {typeSymbol.ToDisplayString(_format)}"
        );

    private static INamedTypeSymbol? GetGenericTypeOrInterface(
        INamedTypeSymbol symbol,
        INamedTypeSymbol genericTypeDefinition
    )
    {
        if (SymbolEqualityComparer.Default.Equals(symbol.OriginalDefinition, genericTypeDefinition.OriginalDefinition))
        {
            return symbol;
        }

        return symbol.AllInterfaces.FirstOrDefault(i =>
            SymbolEqualityComparer.Default.Equals(i.OriginalDefinition, genericTypeDefinition.OriginalDefinition)
        );
    }

    public static bool HasJsonIgnoreAttribute(IPropertySymbol property)
    {
        foreach (var attributeData in property.GetAttributes())
        {
            if (
                attributeData.AttributeClass is { Name: "JsonIgnoreAttribute" } attr
                && attr.ContainingNamespace?.ToDisplayString() == "System.Text.Json.Serialization"
            )
            {
                // Check for named arguments (e.g., Condition = ...)
                foreach (var namedArg in attributeData.NamedArguments)
                {
                    if (namedArg.Key == "Condition")
                    {
                        // If Condition is specified, only return true if it's Always (value 1)
                        // Never = 0, WhenWritingDefault = 2, WhenWritingNull = 3
                        if (namedArg.Value.Value is int conditionValue)
                        {
                            return conditionValue == 1; // JsonIgnoreCondition.Always
                        }
                    }
                }

                return true; // No Condition specified, so ignore unconditionally
            }
        }

        return false;
    }

    public static bool HasJsonIncludeAttribute(IPropertySymbol property)
    {
        foreach (var attributeData in property.GetAttributes())
        {
            if (
                attributeData.AttributeClass is { Name: "JsonIncludeAttribute" } attr
                && attr.ContainingNamespace?.ToDisplayString() == "System.Text.Json.Serialization"
            )
            {
                return true;
            }
        }

        return false;
    }

    public static bool HasBindNeverAttribute(IPropertySymbol property)
    {
        foreach (var attributeData in property.GetAttributes())
        {
            if (
                attributeData.AttributeClass is { Name: "BindNeverAttribute" } attr
                && attr.ContainingNamespace?.ToDisplayString() == "Microsoft.AspNetCore.Mvc.ModelBinding"
            )
            {
                return true;
            }
        }

        return false;
    }
}
