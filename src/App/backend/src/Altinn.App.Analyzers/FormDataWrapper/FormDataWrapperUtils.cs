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

    /// <summary>
    /// Reads the model into a tree of nodes. A property that the generated code cannot handle gets a node that says
    /// why, and an ALTINNAPP0003 diagnostic in <paramref name="diagnostics"/>, at the property when it is in source,
    /// or else at <paramref name="classLocation"/>.
    /// </summary>
    public static ModelPathNode? CreateRootSymbolNode(
        string classFullName,
        Compilation compilation,
        List<Diagnostic> diagnostics,
        Location? classLocation = null
    )
    {
        var rootSymbol = compilation.GetBestTypeByMetadataName(classFullName);
        if (rootSymbol == null)
        {
            return null;
        }

        var context = new ReadContext(
            compilation,
            diagnostics,
            classLocation ?? Location.None,
            SourceReaderUtils.GetCollectionTypeSymbols(compilation)
        );
        var propertyTypeInfo = SourceReaderUtils.GetTypeFromProperty(rootSymbol, context.CollectionTypeSymbols, out _);

        return new ModelPathNode(
            "",
            "",
            propertyTypeInfo.PropertyTypeString,
            propertyTypeInfo.IsNullable,
            GetNodeProperties(rootSymbol, context, depth: 1)
        );
    }

    private sealed class ReadContext(
        Compilation compilation,
        List<Diagnostic> diagnostics,
        Location classLocation,
        SourceReaderUtils.CollectionTypeSymbols? collectionTypeSymbols
    )
    {
        public Compilation Compilation { get; } = compilation;
        public List<Diagnostic> Diagnostics { get; } = diagnostics;
        public Location ClassLocation { get; } = classLocation;
        public SourceReaderUtils.CollectionTypeSymbols? CollectionTypeSymbols { get; } = collectionTypeSymbols;

        /// <summary>
        /// The types from the root to the one being read
        /// </summary>
        public HashSet<ITypeSymbol> TypesOnPath { get; } = new(SymbolEqualityComparer.Default);

        /// <summary>
        /// The diagnostics already reported for each property, so that a type used in several places gets one
        /// </summary>
        private readonly HashSet<(string, ISymbol)> _reported = new(new ReportedComparer());

        /// <summary>
        /// Adds a diagnostic for a property, once for each property and descriptor. It is shown on the property, where
        /// #pragma can suppress it, or else on the model in applicationmetadata.json. The descriptor gives the
        /// severity, so a diagnostic need not be a warning.
        /// </summary>
        public void Report(DiagnosticDescriptor descriptor, IPropertySymbol property, params object?[] messageArgs)
        {
            if (!_reported.Add((descriptor.Id, property.OriginalDefinition)))
            {
                return;
            }
            Diagnostics.Add(
                Diagnostic.Create(
                    descriptor,
                    property.Locations.FirstOrDefault(l => l.IsInSource) ?? ClassLocation,
                    messageArgs
                )
            );
        }

        private sealed class ReportedComparer : IEqualityComparer<(string, ISymbol)>
        {
            public bool Equals((string, ISymbol) x, (string, ISymbol) y) =>
                x.Item1 == y.Item1 && SymbolEqualityComparer.Default.Equals(x.Item2, y.Item2);

            public int GetHashCode((string, ISymbol) obj) =>
                StringComparer.Ordinal.GetHashCode(obj.Item1) ^ SymbolEqualityComparer.Default.GetHashCode(obj.Item2);
        }
    }

    /// <summary>
    /// A type whose properties are read into the tree: not a value in JSON, such as a string or an enum
    /// </summary>
    private static bool HasNodeProperties(ITypeSymbol typeSymbol) =>
        typeSymbol is INamedTypeSymbol namedTypeSymbol
        && namedTypeSymbol.TypeKind != TypeKind.Enum
        && !IsJsonValueType(namedTypeSymbol.ContainingNamespace?.ToDisplayString(), namedTypeSymbol.Name);

    private static ModelPathNode[]? GetNodeProperties(ITypeSymbol typeSymbol, ReadContext context, int depth)
    {
        if (!HasNodeProperties(typeSymbol))
        {
            return null;
        }
        var namedTypeSymbol = (INamedTypeSymbol)typeSymbol;
        var compilation = context.Compilation;

        var canBeCreated = CanBeCreated(namedTypeSymbol, compilation);
        var nodeProperties = new List<ModelPathNode>();
        context.TypesOnPath.Add(namedTypeSymbol);
        foreach (var property in GetPropertiesIncludingInherited(namedTypeSymbol, compilation))
        {
            if (PropertyShouldBeSkipped(property, compilation))
            {
                // Skip static, readonly, writeonly, implicitly declared, private and indexer properties
                continue;
            }

            // The generated Get, Set and RemoveField read and assign the property outside an object initializer, which
            // these accessors do not allow
            if (HasInaccessibleAccessor(property, compilation))
            {
                nodeProperties.Add(
                    NotSupported(property, "Properties with a non-public accessor are not supported", context)
                );
                continue;
            }
            if (property.SetMethod is { IsInitOnly: true })
            {
                nodeProperties.Add(
                    NotSupported(property, "Properties with an init accessor are not supported", context)
                );
                continue;
            }
            var propertyTypeInfo = SourceReaderUtils.GetTypeFromProperty(
                property.Type,
                context.CollectionTypeSymbols,
                out var notSupportedReason
            );
            if (notSupportedReason is not null)
            {
                nodeProperties.Add(NotSupported(property, notSupportedReason, context));
                continue;
            }

            if (HasNodeProperties(propertyTypeInfo.PropertyType))
            {
                var propertyType = propertyTypeInfo.PropertyType;
                // The generic definition, as the name of a type argument that grows on each level can be long
                var type = SourceReaderUtils.TypeSymbolToString(propertyType.OriginalDefinition);
                // Reading a type that contains itself would not end, and the stack overflow takes the compiler down
                // with it. A generic type can also come back with a larger type argument on each level.
                var reason =
                    context.TypesOnPath.Any(typeOnPath => IsOrGrowsFrom(propertyType, typeOnPath))
                        ? $"Types that contain themselves are not supported. Type: {type}"
                    : depth >= MaxDepth
                        ? $"Types nested more than {MaxDepth} levels deep are not supported. Type: {type}"
                    : null;
                if (reason is not null)
                {
                    nodeProperties.Add(NotSupported(property, reason, context));
                    continue;
                }
            }

            var cSharpName = property.Name;
            var jsonName = SourceReaderUtils.GetJsonName(property) ?? cSharpName;

            var isNonNullableValueType =
                propertyTypeInfo.PropertyCollectionType is null
                && propertyTypeInfo.PropertyType.IsValueType
                && !propertyTypeInfo.IsNullable;

            var subProperties = GetNodeProperties(propertyTypeInfo.PropertyType, context, depth + 1);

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
                    isArray: propertyTypeInfo.IsArray
                )
            );
        }
        context.TypesOnPath.Remove(namedTypeSymbol);
        return nodeProperties.ToArray();
    }

    /// <summary>
    /// <paramref name="type"/> is <paramref name="typeOnPath"/>, or the same generic type with each of the type
    /// arguments of <paramref name="typeOnPath"/> inside its own, such as <c>Node&lt;List&lt;T&gt;&gt;</c> in
    /// <c>Node&lt;T&gt;</c>, which would grow on each level
    /// </summary>
    private static bool IsOrGrowsFrom(ITypeSymbol type, ITypeSymbol typeOnPath) =>
        SymbolEqualityComparer.Default.Equals(type, typeOnPath)
        || (
            type is INamedTypeSymbol { IsGenericType: true } namedType
            && typeOnPath is INamedTypeSymbol { IsGenericType: true } namedTypeOnPath
            && SymbolEqualityComparer.Default.Equals(namedType.OriginalDefinition, namedTypeOnPath.OriginalDefinition)
            && namedTypeOnPath.TypeArguments.All(argument =>
                namedType.TypeArguments.Any(ownArgument => Contains(ownArgument, argument))
            )
        );

    private static bool Contains(ITypeSymbol type, ITypeSymbol part) =>
        SymbolEqualityComparer.Default.Equals(type, part)
        || (type is INamedTypeSymbol namedType && namedType.TypeArguments.Any(argument => Contains(argument, part)))
        || (type is IArrayTypeSymbol arrayType && Contains(arrayType.ElementType, part));

    /// <summary>
    /// A node for a property that the generated code does not support, and its ALTINNAPP0003 diagnostic
    /// </summary>
    private static ModelPathNode NotSupported(IPropertySymbol property, string reason, ReadContext context)
    {
        var propertyName = property.ToDisplayString();
        context.Report(Diagnostics.FormDataWrapperGenerator.ModelNotSupported, property, propertyName, reason);

        var (type, isNullable) = SourceReaderUtils.UnwrapNullable(property.Type);
        return ModelPathNode.NotSupported(
            property.Name,
            SourceReaderUtils.GetJsonName(property) ?? property.Name,
            SourceReaderUtils.TypeSymbolToString(type),
            isNullable,
            $"{propertyName} is not supported by the generated form data wrapper (ALTINNAPP0003): {reason}",
            HasInaccessibleAccessor(property, context.Compilation)
                ? SourceReaderUtils.TypeSymbolToString(property.ContainingType)
                : null
        );
    }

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
