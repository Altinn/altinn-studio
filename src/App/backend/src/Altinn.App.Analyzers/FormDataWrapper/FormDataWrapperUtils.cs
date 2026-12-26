using Altinn.App.Analyzers.SourceTextGenerator;
using Altinn.App.Analyzers.Utils;
using Altinn.Studio.Common.Serialization;

namespace Altinn.App.Analyzers;

public static class FormDataWrapperUtils
{
    // System.Text.Json reads and writes no deeper than this by default
    private const int MaxDepth = 64;

    public static bool IsApplicationMetadataFile(AdditionalText text)
    {
        return text.Path.Replace('\\', '/').EndsWith("config/applicationmetadata.json");
    }

    public static IEnumerable<(string classFullName, Location classLocation)> ParseModelClassOrDiagnostic(
        AdditionalText text,
        CancellationToken token,
        List<Diagnostic>? diagnostics = null
    )
    {
        var rootClasses = new List<(string classFullName, Location classLocation)>();
        var textContent = text.GetText(token)?.ToString();
        if (textContent is null)
        {
            diagnostics?.Add(
                Diagnostic.Create(
                    Diagnostics.FormDataWrapperGenerator.AppMetadataError,
                    FileLocationHelper.GetLocation(text, 0, null),
                    ["Failed to read"]
                )
            );
            return rootClasses;
        }

        using var reader = AppFileJson.CreateReader();
        if (!reader.TryRead(textContent, out var appMetadata, out var error))
        {
            diagnostics?.Add(
                Diagnostic.Create(
                    Diagnostics.FormDataWrapperGenerator.AppMetadataError,
                    FileLocationHelper.GetLocation(text, error.Index, error.EndIndex),
                    [error.Describe(textContent)]
                )
            );
            return rootClasses;
        }

        if (appMetadata.Type != NanoJsonType.Object)
        {
            diagnostics?.Add(
                Diagnostic.Create(
                    Diagnostics.FormDataWrapperGenerator.AppMetadataError,
                    FileLocationHelper.GetLocation(text, appMetadata.Start, appMetadata.End),
                    ["not a valid JSON object"]
                )
            );
            return rootClasses;
        }

        var dataTypes = appMetadata.GetProperty("dataTypes");
        if (dataTypes.Type != NanoJsonType.Array)
        {
            diagnostics?.Add(
                Diagnostic.Create(
                    Diagnostics.FormDataWrapperGenerator.AppMetadataError,
                    FileLocationHelper.GetLocation(text, appMetadata.Start, appMetadata.End),
                    ["the property dataTypes is not a valid JSON array"]
                )
            );
            return rootClasses;
        }

        foreach (var dataType in dataTypes.EnumerateArray())
        {
            if (dataType.Type != NanoJsonType.Object)
            {
                diagnostics?.Add(
                    Diagnostic.Create(
                        Diagnostics.FormDataWrapperGenerator.AppMetadataError,
                        FileLocationHelper.GetLocation(text, appMetadata.Start, appMetadata.End),
                        ["an entry in dataTypes is not a JSON object"]
                    )
                );
                continue;
            }

            var appLogic = dataType.GetProperty("appLogic");
            if (appLogic.Type == NanoJsonType.Undefined)
            {
                continue;
            }

            if (appLogic.Type != NanoJsonType.Object)
            {
                diagnostics?.Add(
                    Diagnostic.Create(
                        Diagnostics.FormDataWrapperGenerator.AppMetadataError,
                        FileLocationHelper.GetLocation(text, appMetadata.Start, appMetadata.End),
                        ["dataTypes.appLogic is not a valid JSON object"]
                    )
                );
                continue;
            }

            var classRef = appLogic.GetProperty("classRef");
            if (!classRef.TryGetString(out var classFullName))
            {
                continue;
            }

            rootClasses.Add(new(classFullName, FileLocationHelper.GetLocation(text, classRef.Start, classRef.End)));
        }

        return rootClasses;
    }

    public static ModelPathNode? CreateRootSymbolNode(
        string classFullName,
        Compilation compilation,
        List<Diagnostic> diagnostics
    )
    {
        var rootSymbol = compilation.GetBestTypeByMetadataName(classFullName);
        if (rootSymbol == null)
        {
            return null;
        }

        var collectionTypeSymbols = SourceReaderUtils.GetCollectionTypeSymbols(compilation);
        var propertyTypeInfo = SourceReaderUtils.GetTypeFromProperty(rootSymbol, collectionTypeSymbols);
        var properties = GetNodeProperties(rootSymbol, compilation, diagnostics, collectionTypeSymbols, depth: 1);

        return new ModelPathNode(
            "",
            "",
            propertyTypeInfo.PropertyTypeString,
            propertyTypeInfo.IsNullable,
            properties,
            calculatedValues: GetCalculatedValues(rootSymbol, properties, compilation)
        );
    }

    private static ModelPathNode[]? GetNodeProperties(
        ITypeSymbol typeSymbol,
        Compilation compilation,
        List<Diagnostic> diagnostics,
        SourceReaderUtils.CollectionTypeSymbols? collectionTypeSymbols,
        int depth
    )
    {
        if (typeSymbol is not INamedTypeSymbol namedTypeSymbol)
        {
            return null;
        }

        // If this is a JSON value type, we do not want to explore its properties
        if (IsJsonValueType(namedTypeSymbol.ContainingNamespace?.ToDisplayString(), namedTypeSymbol.Name))
        {
            return null;
        }

        // Reading a type that contains itself would not end, and the stack overflow takes the compiler down with it.
        // The type need not repeat on the way: a generic one can come back with a larger type argument each time.
        if (depth > MaxDepth)
        {
            throw new NotSupportedException(
                $"Types nested more than {MaxDepth} levels deep are not supported, as when a type contains itself. Type: {SourceReaderUtils.TypeSymbolToString(namedTypeSymbol.OriginalDefinition)}"
            );
        }

        var canBeCreated = CanBeCreated(namedTypeSymbol, compilation);
        var nodeProperties = new List<ModelPathNode>();
        foreach (var property in GetPropertiesIncludingInherited(namedTypeSymbol, compilation))
        {
            if (PropertyShouldBeSkipped(property, compilation))
            {
                // Skip static, readonly, writeonly, implicitly declared, private and indexer properties
                continue;
            }

            // The generated Get, Set and RemoveField read and assign the property outside an object initializer
            if (property.SetMethod is { IsInitOnly: true } || HasInaccessibleAccessor(property, compilation))
            {
                throw new NotSupportedException(
                    $"Properties with an init or non-public accessor are not supported. Property: {property.ToDisplayString()}"
                );
            }
            var propertyTypeInfo = SourceReaderUtils.GetTypeFromProperty(property.Type, collectionTypeSymbols);

            var cSharpName = property.Name;
            var jsonName = SourceReaderUtils.GetJsonName(property);

            var isNonNullableValueType =
                propertyTypeInfo.PropertyCollectionType is null
                && propertyTypeInfo.PropertyType.IsValueType
                && !propertyTypeInfo.IsNullable;

            var subProperties = GetNodeProperties(
                propertyTypeInfo.PropertyType,
                compilation,
                diagnostics,
                collectionTypeSymbols,
                depth + 1
            );

            nodeProperties.Add(
                new ModelPathNode(
                    cSharpName,
                    jsonName,
                    propertyTypeInfo.PropertyTypeString,
                    propertyTypeInfo.IsNullable,
                    subProperties,
                    propertyTypeInfo.PropertyCollectionTypeString,
                    propertyTypeInfo.IsNullableCollection,
                    propertyTypeInfo.IsIndexableCollection,
                    isNonNullableValueType,
                    hasInitialValue: isNonNullableValueType
                        && canBeCreated
                        && MayHaveInitialValue(property, namedTypeSymbol),
                    calculatedValues: GetCalculatedValues(propertyTypeInfo.PropertyType, subProperties, compilation),
                    isLeftOutOfWrittenJson: SourceReaderUtils.IsLeftOutOfWrittenJson(property)
                )
            );
        }
        return nodeProperties.ToArray();
    }

    /// <summary>
    /// The values that the class calculates and the API writes. Other calculated properties, such as lists, are left out:
    /// an app can have any type there, and none of them may stop its build.
    /// </summary>
    private static ModelPathNode[] GetCalculatedValues(
        ITypeSymbol typeSymbol,
        ModelPathNode[]? properties,
        Compilation compilation
    )
    {
        // Without properties to write, the generated code treats the object as a single value
        if (properties is not { Length: > 0 } || typeSymbol is not INamedTypeSymbol { IsReferenceType: true } type)
        {
            return [];
        }

        var values = new List<ModelPathNode>();
        var jsonNames = new HashSet<string>(properties.Select(property => property.JsonName), StringComparer.Ordinal);
        foreach (var property in GetPropertiesIncludingInherited(type, compilation))
        {
            var jsonName = SourceReaderUtils.GetJsonName(property);
            if (IsCalculatedValue(property, compilation) && IsPlainText(jsonName) && jsonNames.Add(jsonName))
            {
                var isKeyword = SyntaxFacts.IsReservedKeyword(SyntaxFacts.GetKeywordKind(property.Name));
                var (valueType, isNullable) = SourceReaderUtils.UnwrapNullable(property.Type);
                values.Add(
                    new ModelPathNode(
                        isKeyword ? $"@{property.Name}" : property.Name,
                        jsonName,
                        SourceReaderUtils.TypeSymbolToString(valueType),
                        isNullable
                    )
                );
            }
        }
        return values.ToArray();
    }

    private static bool IsCalculatedValue(IPropertySymbol property, Compilation compilation) =>
        property
            is {
                IsStatic: false,
                IsIndexer: false,
                DeclaredAccessibility: Accessibility.Public,
                GetMethod.DeclaredAccessibility: Accessibility.Public,
            }
        && (property.SetMethod is null || HasInaccessibleAccessor(property, compilation))
        && !IsInSystemNamespace(property.ContainingType)
        && SourceReaderUtils.UnwrapNullable(property.Type).UnwrappedSymbol is INamedTypeSymbol valueType
        && (
            IsJsonValueType(valueType.ContainingNamespace?.ToDisplayString(), valueType.Name)
            || valueType.TypeKind is TypeKind.Enum
        )
        && !SourceReaderUtils.IsLeftOutOfWrittenJson(property)
        && !SourceReaderUtils.HasBindNeverAttribute(property)
        // Reading it from the generated code would be a warning or an error in the app's build
        && !property
            .GetAttributes()
            .AddRange(property.GetMethod.GetAttributes())
            .Any(attribute => attribute.AttributeClass is { Name: "ObsoleteAttribute" or "ExperimentalAttribute" });

    /// <summary>The name can be written between quotes in the generated code</summary>
    private static bool IsPlainText(string jsonName) =>
        !jsonName.Any(character =>
            character is '"' or '\\' || char.IsControl(character) || SyntaxFacts.IsNewLine(character)
        );

    /// <summary>
    /// Generated code can write <c>new T()</c>: a class that is not abstract, has a parameterless constructor it can
    /// access, and no required members
    /// </summary>
    private static bool CanBeCreated(ITypeSymbol typeSymbol, Compilation compilation)
    {
        if (typeSymbol is not INamedTypeSymbol { TypeKind: TypeKind.Class, IsAbstract: false } namedTypeSymbol)
        {
            return false;
        }
        if (
            !namedTypeSymbol.InstanceConstructors.Any(constructor =>
                constructor.Parameters.Length == 0
                && compilation.IsSymbolAccessibleWithin(constructor, compilation.Assembly)
            )
        )
        {
            return false;
        }
        for (INamedTypeSymbol? type = namedTypeSymbol; type is not null; type = type.BaseType)
        {
            if (
                type.GetMembers()
                    .Any(member => member is IPropertySymbol { IsRequired: true } or IFieldSymbol { IsRequired: true })
            )
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>
    /// A new object of the type may give the property another value than default: the property has an initializer
    /// or accessors with a body, or the type or a base class declares a constructor. Code that is not in the
    /// compilation could do anything, so it may too.
    /// </summary>
    private static bool MayHaveInitialValue(IPropertySymbol property, INamedTypeSymbol typeSymbol)
    {
        for (
            INamedTypeSymbol? type = typeSymbol;
            type is not null && type.SpecialType != SpecialType.System_Object;
            type = type.BaseType
        )
        {
            if (
                type.DeclaringSyntaxReferences.IsEmpty
                || type.InstanceConstructors.Any(constructor => !constructor.IsImplicitlyDeclared)
            )
            {
                return true;
            }
        }

        if (property.DeclaringSyntaxReferences.IsEmpty)
        {
            return true;
        }
        foreach (var reference in property.DeclaringSyntaxReferences)
        {
            if (
                reference.GetSyntax() is not PropertyDeclarationSyntax declaration
                || declaration.Initializer is not null
                || declaration.ExpressionBody is not null
                || declaration.AccessorList is null
                || declaration.AccessorList.Accessors.Any(accessor =>
                    accessor.Body is not null || accessor.ExpressionBody is not null
                )
            )
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// The properties of the type, then those of its base classes from the nearest one.
    /// A member that the generated code can access hides the base class properties with the same name, as in C#
    /// member lookup.
    /// </summary>
    /// <remarks>
    /// Base classes in System are left out: with List&lt;T&gt;.Capacity as a model property, a class that derives
    /// from List&lt;T&gt; would be copied without its items.
    /// </remarks>
    private static IEnumerable<IPropertySymbol> GetPropertiesIncludingInherited(
        INamedTypeSymbol typeSymbol,
        Compilation compilation
    )
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        INamedTypeSymbol? type = typeSymbol;
        do
        {
            foreach (var member in type.GetMembers())
            {
                if (
                    compilation.IsSymbolAccessibleWithin(member, compilation.Assembly)
                    && names.Add(member.Name)
                    && member is IPropertySymbol property
                )
                {
                    yield return property;
                }
            }
            type = type.BaseType;
        } while (type is not null && !IsInSystemNamespace(type));
    }

    private static bool IsInSystemNamespace(INamedTypeSymbol type)
    {
        var ns = type.ContainingNamespace?.ToDisplayString();
        return ns == "System" || ns?.StartsWith("System.", StringComparison.Ordinal) == true;
    }

    /// <summary>
    /// Determine if the given symbol represents something that System.Text.Json can serialize as a JSON value
    /// (primitive types, string, DateTime, Guid, Uri)
    /// </summary>
    /// <remarks>
    /// Based on https://learn.microsoft.com/en-us/dotnet/standard/serialization/system-text-json/supported-types#supported-key-types
    /// </remarks>
    public static bool IsJsonValueType(string? ns, string name) =>
        ns switch
        {
            "System"
                when name
                    is "Boolean"
                        or "Byte"
                        or "DateTime"
                        or "DateTimeOffset"
                        or "Decimal"
                        or "Double"
                        or "Enum"
                        or "Guid"
                        or "Int16"
                        or "Int32"
                        or "Int64"
                        or "SByte"
                        or "Single"
                        or "String"
                        or "TimeSpan"
                        or "UInt16"
                        or "UInt32"
                        or "UInt64"
                        or "Uri"
                        or "Version" => true,
            // "System.Text.Json" when name is "JsonElement" or "JsonDocument" => true,
            // "System.Text.Json.Nodes" when name is "JsonNode" => true,
            _ => false,
        };

    private static bool HasInaccessibleAccessor(IPropertySymbol property, Compilation compilation) =>
        (property.GetMethod is { } getter && !compilation.IsSymbolAccessibleWithin(getter, compilation.Assembly))
        || (property.SetMethod is { } setter && !compilation.IsSymbolAccessibleWithin(setter, compilation.Assembly));

    private static bool PropertyShouldBeSkipped(IPropertySymbol property, Compilation compilation)
    {
        // Skip static, readonly, writeonly, implicitly declared, private and indexer properties
        if (
            property.IsStatic
            || property.IsReadOnly
            || property.IsWriteOnly
            || property.IsImplicitlyDeclared
            || property.IsIndexer
            || (
                property.DeclaredAccessibility is not Accessibility.Public
                && property.DeclaredAccessibility is not Accessibility.Internal
            )
        )
        {
            return true;
        }

        // Skip properties with an accessor the generated code cannot call, such as a private setter, like read-only ones.
        // With [JsonInclude], System.Text.Json fills the property through that accessor, so it is form data.
        if (HasInaccessibleAccessor(property, compilation) && !SourceReaderUtils.HasJsonIncludeAttribute(property))
        {
            return true;
        }

        // Skip properties of abstract types (cannot be instantiated)
        if (SourceReaderUtils.UnwrapNullable(property.Type).UnwrappedSymbol is INamedTypeSymbol { IsAbstract: true })
        {
            return true;
        }

        // Skip properties with [JsonIgnore]
        if (SourceReaderUtils.HasJsonIgnoreAttribute(property))
        {
            return true;
        }

        // Skip properties with [BindNever]
        // TODO: These could be made "read-only", but skipping them for now as there has not been a use-case yet
        if (SourceReaderUtils.HasBindNeverAttribute(property))
        {
            return true;
        }

        return false;
    }
}
