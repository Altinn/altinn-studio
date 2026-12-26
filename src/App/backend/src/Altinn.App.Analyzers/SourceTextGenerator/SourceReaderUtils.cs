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

    /// <summary>The name the app's API gives the property in JSON</summary>
    public static string GetJsonName(IPropertySymbol symbol)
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

        return ToCamelCase(symbol.Name);
    }

    /// <summary>
    /// The same as <c>JsonNamingPolicy.CamelCase</c>, which the API uses but an analyzer cannot reference
    /// </summary>
    private static string ToCamelCase(string name)
    {
        var chars = name.ToCharArray();
        for (var i = 0; i < chars.Length && char.IsUpper(chars[i]); i++)
        {
            // The last upper case letter in a row starts the next word, as in XMLFile -> xmlFile
            var startsNextWord = i > 0 && i + 1 < chars.Length && !char.IsUpper(chars[i + 1]);
            if (startsNextWord)
            {
                break;
            }
            chars[i] = char.ToLowerInvariant(chars[i]);
        }
        return new string(chars);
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
        bool IsIndexableCollection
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

    internal static PropertyTypeInfo GetTypeFromProperty(
        ITypeSymbol propertyTypeSymbol,
        CollectionTypeSymbols? collectionTypeSymbols
    )
    {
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
                    return new PropertyTypeInfo(
                        PropertyType: collectionValueProperty,
                        IsNullable: isValueNullable,
                        PropertyCollectionType: unwrappedTypeSymbol,
                        IsNullableCollection: isNullable,
                        IsIndexableCollection: GetGenericTypeOrInterface(namedTypeSymbol, symbols.IListOfT) is not null
                    );
                }

                break;
            case IArrayTypeSymbol arrayTypeSymbol:
                // Arrays have never been supported in data models.
                // Just ignore them for now.
                // return (UnwrapNullable(arrayTypeSymbol.ElementType), arrayTypeSymbol);
                throw new NotSupportedException(
                    $"Array types are not supported. Type: {arrayTypeSymbol.ToDisplayString(_format)}"
                );
        }

        return new PropertyTypeInfo(unwrappedTypeSymbol, isNullable, null, false, false);
    }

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

    public static bool HasJsonIgnoreAttribute(IPropertySymbol property) =>
        GetJsonIgnoreCondition(property) == JsonIgnoreConditionAlways;

    /// <summary>
    /// The JSON that the API writes never has the property
    /// </summary>
    public static bool IsLeftOutOfWrittenJson(IPropertySymbol property) =>
        GetJsonIgnoreCondition(property) is JsonIgnoreConditionAlways or JsonIgnoreConditionWhenWriting;

    // The values of JsonIgnoreCondition, which an analyzer cannot reference
    private const int JsonIgnoreConditionAlways = 1;
    private const int JsonIgnoreConditionWhenWriting = 4;

    private static int? GetJsonIgnoreCondition(IPropertySymbol property)
    {
        foreach (var attributeData in property.GetAttributes())
        {
            if (
                attributeData.AttributeClass is { Name: "JsonIgnoreAttribute" } attr
                && attr.ContainingNamespace?.ToDisplayString() == "System.Text.Json.Serialization"
            )
            {
                foreach (var namedArg in attributeData.NamedArguments)
                {
                    if (namedArg is { Key: "Condition", Value.Value: int condition })
                    {
                        return condition;
                    }
                }

                return JsonIgnoreConditionAlways;
            }
        }

        return null;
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
