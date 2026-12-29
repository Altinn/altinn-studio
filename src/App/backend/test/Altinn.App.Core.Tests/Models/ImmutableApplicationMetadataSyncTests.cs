using System.Collections.Immutable;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Altinn.App.Core.Models;
using Altinn.Platform.Storage.Interface.Models;
using Immutable = Altinn.App.Core.Models.Immutable;

namespace Altinn.App.Core.Tests.Models;

/// <summary>
/// Every type <see cref="ApplicationMetadata"/> reaches, from Storage or the app library, has an immutable mirror
/// with the same name and properties in Altinn.App.Core.Models.Immutable. When a package update adds a property or a type, these tests name what the mirror is
/// missing.
/// </summary>
public class ImmutableApplicationMetadataSyncTests
{
    private const string MirrorNamespace = "Altinn.App.Core.Models.Immutable";

    private static readonly Assembly _coreAssembly = typeof(Immutable.ApplicationMetadata).Assembly;
    private static readonly Assembly _storageAssembly = typeof(Application).Assembly;

    /// <summary>
    /// Legacy types that are immutable already, which the mirror holds as they are.
    /// </summary>
    private static readonly Type[] _sharedTypes = [typeof(AppIdentifier)];

    private static readonly Type[] _leafTypes =
    [
        typeof(string),
        typeof(DateTime),
        typeof(DateTimeOffset),
        typeof(decimal),
        typeof(Guid),
        typeof(JsonElement),
    ];

    private static readonly NullabilityInfoContext _nullability = new();

    /// <summary>
    /// Types in the mirror namespace that are not mirrors.
    /// </summary>
    private static readonly Type[] _supportTypes =
    [
        typeof(Immutable.ImmutableOrderedDictionary<,>),
        typeof(Immutable.ImmutableOrderedDictionaryJsonConverterFactory),
        typeof(Immutable.ImmutableOrderedDictionaryNewtonsoftConverter),
    ];

    /// <summary>
    /// Legacy properties the mirror leaves out on purpose, by the legacy type they are reached on, with the reason.
    /// Every other property must be mirrored.
    /// </summary>
    internal static readonly Dictionary<(Type Type, string Property), string> NotMirrored = new()
    {
        // Storage sets these four when it saves the application, overwriting what the app sends, so they are
        // bookkeeping of the Storage copy rather than app configuration
        [(typeof(ApplicationMetadata), nameof(ApplicationMetadata.Created))] =
            "set by Storage when it creates the application",
        [(typeof(ApplicationMetadata), nameof(ApplicationMetadata.CreatedBy))] =
            "set by Storage when it creates the application",
        [(typeof(ApplicationMetadata), nameof(ApplicationMetadata.LastChanged))] =
            "set by Storage when it saves the application",
        [(typeof(ApplicationMetadata), nameof(ApplicationMetadata.LastChangedBy))] =
            "set by Storage when it saves the application",
        [(typeof(ApplicationMetadata), nameof(ApplicationMetadata.VersionId))] =
            "set by Studio to the commit id on the copy it deploys to Storage; not in the app's file, and unread",
        [(typeof(ApplicationMetadata), nameof(ApplicationMetadata.StorageAccountNumber))] =
            "owned by Storage, which keeps its own value when the application is updated; unread by the app",
        // Named by string, since nameof an obsolete member warns
        [(typeof(DataType), "AllowedContributers")] =
            "misspelling of AllowedContributors: ALTINNAPP0605 makes it a build error, and From throws when it lists anything",
    };

    /// <summary>
    /// Legacy lists of entries with a unique id, by the legacy type they are reached on, that the mirror has as an
    /// <see cref="Immutable.ImmutableOrderedDictionary{TKey,TValue}"/> by that id, with the id's property name. Every
    /// other list is an <see cref="ImmutableArray{T}"/>.
    /// </summary>
    internal static readonly Dictionary<(Type Type, string Property), string> KeyedLists = new()
    {
        [(typeof(ApplicationMetadata), nameof(ApplicationMetadata.DataTypes))] = nameof(DataType.Id),
        [(typeof(ApplicationMetadata), nameof(ApplicationMetadata.PresentationFields))] = nameof(DataField.Id),
        [(typeof(ApplicationMetadata), nameof(ApplicationMetadata.DataFields))] = nameof(DataField.Id),
    };

    /// <summary>
    /// Legacy lists where null means something else than empty for a reader, by the legacy type they are reached on,
    /// that the mirror has as a nullable <see cref="ImmutableArray{T}"/> so null stays null. Every other list is a
    /// non-nullable array, empty when the file has none, so a new nullable array has to be added here on purpose.
    /// </summary>
    internal static readonly Dictionary<(Type Type, string Property), string> NullableLists = new()
    {
        [(typeof(DataType), nameof(DataType.AllowedContentTypes))] =
            "null allows any content type, and the OpenAPI docs show it as *",
        [(typeof(InstanceSelection), nameof(InstanceSelection.RowsPerPageOptions))] =
            "null makes the frontend use its default options, [10, 25, 50]",
    };

    /// <summary>
    /// Legacy properties the mirror has under another name, by the legacy type they are reached on, so the mirror
    /// spells them correctly. Any other difference in names fails the sync test.
    /// </summary>
    internal static readonly Dictionary<(Type Type, string Property), string> Renamed = new()
    {
        [(typeof(PartyTypesAllowed), nameof(PartyTypesAllowed.Organisation))] = "Organization",
        [(typeof(DataType), nameof(DataType.EnabledFileAnalysers))] = "EnabledFileAnalyzers",
    };

    /// <summary>
    /// The legacy properties the mirror leaves out, for the round-trip tests.
    /// </summary>
    internal static IEnumerable<PropertyInfo> NotMirroredProperties(Type legacyType) =>
        NotMirrored.Keys.Where(k => k.Type == legacyType).Select(k => k.Type.GetProperty(k.Property)!);

    [Fact]
    public void NotMirrored_ListsExistingProperties()
    {
        foreach (
            var (type, property) in NotMirrored
                .Keys.Concat(Renamed.Keys)
                .Concat(KeyedLists.Keys)
                .Concat(NullableLists.Keys)
        )
        {
            Assert.True(type.GetProperty(property) is not null, $"{type.FullName}.{property} no longer exists");
        }
    }

    [Fact]
    public void MirrorTypes_DeriveDirectlyFromObjectAndImplementNothing()
    {
        foreach (var type in GetMirrorTypes())
        {
            Assert.True(type.BaseType == typeof(object), $"{type.Name} derives from {type.BaseType}");
            Assert.True(type.IsSealed && type.IsClass, $"{type.Name} is not a sealed class");
            Assert.True(
                type.GetInterfaces().Length == 0,
                $"{type.Name} implements {string.Join(", ", type.GetInterfaces().Select(i => i.Name))}"
            );
        }
    }

    [Fact]
    public void EveryLegacyProperty_HasAMirrorProperty()
    {
        var (_, errors) = Walk();

        Assert.True(errors.Count == 0, string.Join(Environment.NewLine, errors));
    }

    [Fact]
    public void EveryMirrorType_MirrorsAReachableLegacyType()
    {
        var (pairs, _) = Walk();
        var reached = pairs.Values.ToHashSet();

        var unreached = GetMirrorTypes().Where(t => !reached.Contains(t)).Select(t => t.Name).ToList();

        Assert.True(
            unreached.Count == 0,
            $"Mirror types that ApplicationMetadata no longer reaches: {string.Join(", ", unreached)}"
        );
    }

    [Fact]
    public void Walk_ReachesNestedTypes()
    {
        var (pairs, _) = Walk();

        Assert.Equal(typeof(Immutable.ShadowFields), pairs[typeof(ShadowFields)]);
        Assert.Equal(typeof(Immutable.InstanceSelection), pairs[typeof(InstanceSelection)]);
        Assert.Equal(typeof(Immutable.SyncAdapterSettings), pairs[typeof(SyncAdapterSettings)]);
    }

    public static TheoryData<Type> MirrorTypes() => new(GetMirrorTypes());

    [Theory]
    [MemberData(nameof(MirrorTypes))]
    public void MirrorType_IsImmutable(Type type)
    {
        const BindingFlags Declared =
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

        Assert.True(type.IsSealed, $"{type.Name} is not sealed");
        Assert.Equal(typeof(object), type.BaseType);

        foreach (var property in type.GetProperties(Declared))
        {
            if (property.SetMethod is { } setter)
            {
                var isInit = setter.ReturnParameter.GetRequiredCustomModifiers().Contains(typeof(IsExternalInit));
                Assert.True(isInit, $"{type.Name}.{property.Name} has a setter that is not init-only");
            }

            Assert.True(
                IsImmutableType(property.PropertyType),
                $"{type.Name}.{property.Name} is a {property.PropertyType}, which is not known to be immutable"
            );
        }

        foreach (var field in type.GetFields(Declared))
        {
            Assert.True(field.IsInitOnly, $"{type.Name}.{field.Name} is a field that is not readonly");
        }
    }

    [Theory]
    [MemberData(nameof(MirrorTypes))]
    public void MirrorType_PublicInitPropertiesAreRequired(Type type)
    {
        foreach (var property in type.GetProperties(BindingFlags.Instance | BindingFlags.Public))
        {
            if (property.SetMethod is not { IsPublic: true })
            {
                // A derived property, such as ApplicationMetadata.AppIdentifier, which the init of Id sets
                continue;
            }

            if (property.GetCustomAttribute<ObsoleteAttribute>() is not null)
            {
                // C# does not allow a required member to be obsolete, so an obsolete one must have a valid value when
                // it is not set
                var unset = property.GetValue(Activator.CreateInstance(type, nonPublic: true));
                var propertyType = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
                if (propertyType.IsGenericType && propertyType.GetGenericTypeDefinition() == typeof(ImmutableArray<>))
                {
                    var isDefault =
                        unset is not null
                        && (bool)propertyType.GetProperty(nameof(ImmutableArray<int>.IsDefault))!.GetValue(unset)!;
                    Assert.False(
                        isDefault,
                        $"{type.Name}.{property.Name} is obsolete, so not required, and is a default array when not set"
                    );
                }
                else if (
                    propertyType.IsGenericType
                    && propertyType.GetGenericTypeDefinition() == typeof(Immutable.ImmutableOrderedDictionary<,>)
                )
                {
                    Assert.True(
                        unset is not null,
                        $"{type.Name}.{property.Name} is obsolete, so not required, and is null when not set"
                    );
                }
                continue;
            }

            Assert.True(
                property.GetCustomAttribute<RequiredMemberAttribute>() is not null,
                $"{type.Name}.{property.Name} is not required, so an object initializer can leave it out"
            );
        }
    }

    [Theory]
    [MemberData(nameof(MirrorTypes))]
    public void MirrorType_CollectionInitRejectsDefaultAndNull(Type type)
    {
        var instance = Activator.CreateInstance(type, nonPublic: true)!;

        foreach (var property in GetCollectionProperties(type))
        {
            // A default ImmutableArray, also for a nullable one, or null for a dictionary
            var arrayType = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
            var invalid = arrayType.IsValueType ? Activator.CreateInstance(arrayType) : null;
            Assert.True(property.SetMethod is not null, $"{type.Name}.{property.Name} has no init accessor");

            var exception = Assert.Throws<TargetInvocationException>(() => property.SetValue(instance, invalid));

            Assert.IsAssignableFrom<ArgumentException>(exception.InnerException);
            if (Nullable.GetUnderlyingType(property.PropertyType) is not null)
            {
                // Null means something for a nullable array, so it is allowed
                property.SetValue(instance, null);
                Assert.Null(property.GetValue(instance));
            }
        }
    }

    private static IEnumerable<PropertyInfo> GetCollectionProperties(Type type) =>
        type.GetProperties(BindingFlags.Instance | BindingFlags.Public)
            .Where(p =>
                (Nullable.GetUnderlyingType(p.PropertyType) ?? p.PropertyType) is { IsGenericType: true } t
                && (
                    t.GetGenericTypeDefinition() == typeof(ImmutableArray<>)
                    || t.GetGenericTypeDefinition() == typeof(Immutable.ImmutableOrderedDictionary<,>)
                )
            );

    [Fact]
    public void ImmutableOrderedDictionary_IsImmutable()
    {
        const BindingFlags Declared =
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        var type = typeof(Immutable.ImmutableOrderedDictionary<,>);

        Assert.True(type.IsSealed);
        Assert.All(type.GetProperties(Declared), p => Assert.True(p.SetMethod is null, $"{p.Name} has a setter"));
        Assert.All(type.GetFields(Declared), f => Assert.True(f.IsInitOnly, $"{f.Name} is not readonly"));
    }

    /// <summary>
    /// Walks from <see cref="ApplicationMetadata"/> through the types of its properties, pairing each legacy type
    /// with its mirror and listing every difference.
    /// </summary>
    private static (Dictionary<Type, Type> Pairs, List<string> Errors) Walk()
    {
        var pairs = new Dictionary<Type, Type>
        {
            [typeof(ApplicationMetadata)] = typeof(Immutable.ApplicationMetadata),
        };
        var errors = new List<string>();
        var queue = new Queue<(Type Legacy, Type Mirror)>([
            (typeof(ApplicationMetadata), typeof(Immutable.ApplicationMetadata)),
        ]);

        while (queue.TryDequeue(out var pair))
        {
            var (legacy, mirror) = pair;
            var mirrorName = $"Immutable.{mirror.Name}";
            foreach (var field in legacy.GetFields(BindingFlags.Instance | BindingFlags.Public))
            {
                errors.Add($"{legacy.FullName}.{field.Name} is a public field, which the mirror does not copy");
            }

            var legacyProperties = GetProperties(legacy);
            var mirrorProperties = GetProperties(mirror);
            if (mirror.GetMethod("ToLegacy", Type.EmptyTypes)?.ReturnType != legacy)
            {
                errors.Add($"{mirrorName}.ToLegacy() does not return a {legacy.FullName}");
            }

            foreach (var (name, legacyProperty) in legacyProperties)
            {
                var context = $"{legacyProperty.DeclaringType?.FullName}.{name}";
                if (NotMirrored.ContainsKey((legacy, name)))
                {
                    if (mirrorProperties.ContainsKey(name))
                    {
                        errors.Add($"{mirrorName}.{name} mirrors {context}, which is listed as not mirrored");
                    }
                    continue;
                }

                Action<Type, Type> addPair = (l, m) =>
                {
                    if (pairs.TryAdd(l, m))
                    {
                        queue.Enqueue((l, m));
                        if (pairs.Count(p => p.Value == m) > 1)
                        {
                            errors.Add($"{l.FullName} and another legacy type share the mirror {m.FullName}");
                        }
                    }
                };
                var expected = KeyedLists.TryGetValue((legacy, name), out var idProperty)
                    ? ExpectedKeyedMirrorType(legacyProperty.PropertyType, idProperty, context, errors, addPair)
                    : ExpectedMirrorType(legacyProperty.PropertyType, context, errors, addPair);
                if (NullableLists.ContainsKey((legacy, name)))
                {
                    expected =
                        expected is { IsGenericType: true }
                        && expected.GetGenericTypeDefinition() == typeof(ImmutableArray<>)
                            ? typeof(Nullable<>).MakeGenericType(expected)
                            : null;
                    if (expected is null)
                    {
                        errors.Add($"{context} is listed as a nullable list, but is not a list");
                    }
                }
                var mirrorPropertyName = Renamed.GetValueOrDefault((legacy, name), name);
                if (!mirrorProperties.TryGetValue(mirrorPropertyName, out var mirrorProperty))
                {
                    errors.Add(
                        $"{mirrorName} has no property {mirrorPropertyName} for {context} ({Describe(legacyProperty)}); "
                            + $"add it as {(expected is null ? "?" : Describe(expected, IsNullable(legacyProperty)))}"
                    );
                    continue;
                }

                if (expected is not null && mirrorProperty.PropertyType != expected)
                {
                    errors.Add(
                        $"{mirrorName}.{mirrorPropertyName} is {Describe(mirrorProperty.PropertyType)}, but {context} "
                            + $"({Describe(legacyProperty)}) needs {Describe(expected)}"
                    );
                }

                if (
                    expected is { IsGenericType: true }
                    && expected.GetGenericTypeDefinition() == typeof(Immutable.ImmutableOrderedDictionary<,>)
                )
                {
                    // A missing dictionary is empty, like a missing list
                    if (IsNullable(mirrorProperty))
                    {
                        errors.Add(
                            $"{mirrorName}.{mirrorPropertyName} is nullable, but a dictionary is empty when the file has none"
                        );
                    }
                }
                else if (expected is { IsValueType: false })
                {
                    // The mirror keeps the legacy annotation, and a property Storage does not annotate is nullable
                    if (IsNullable(legacyProperty) != IsNullable(mirrorProperty))
                    {
                        errors.Add(
                            $"{mirrorName}.{mirrorPropertyName} is {(IsNullable(mirrorProperty) ? "nullable" : "not nullable")}, "
                                + $"but {context} is {(IsNullable(legacyProperty) ? "nullable" : "not nullable")}"
                        );
                    }
                }

                var legacyObsolete = legacyProperty.GetCustomAttribute<ObsoleteAttribute>()?.Message;
                var mirrorObsolete = mirrorProperty.GetCustomAttribute<ObsoleteAttribute>()?.Message;
                if (legacyObsolete != mirrorObsolete)
                {
                    errors.Add(
                        $"{mirrorName}.{mirrorPropertyName} is marked [Obsolete(\"{mirrorObsolete}\")], but {context} is marked "
                            + $"[Obsolete(\"{legacyObsolete}\")]"
                    );
                }
            }

            var mirroredNames = legacyProperties.Keys.Select(n => Renamed.GetValueOrDefault((legacy, n), n));
            foreach (var name in mirrorProperties.Keys.Except(mirroredNames))
            {
                errors.Add($"{mirrorName}.{name} has no property in {legacy.FullName} to mirror");
            }
        }

        return (pairs, errors);
    }

    /// <summary>
    /// The dictionary the mirror must use for a legacy list of entries keyed by <paramref name="idProperty"/>, or null
    /// when there is none.
    /// </summary>
    private static Type? ExpectedKeyedMirrorType(
        Type legacy,
        string idProperty,
        string context,
        List<string> errors,
        Action<Type, Type> addPair
    )
    {
        if (GetListElementType(legacy) is not { } element)
        {
            errors.Add($"{context} is listed as keyed by {idProperty}, but is not a list");
            return null;
        }

        if (element.GetProperty(idProperty)?.PropertyType != typeof(string))
        {
            errors.Add($"{context} is listed as keyed by {idProperty}, but {element.Name} has no string {idProperty}");
            return null;
        }

        return ExpectedMirrorType(element, context + "[]", errors, addPair) is { } mirrorElement
            ? typeof(Immutable.ImmutableOrderedDictionary<,>).MakeGenericType(typeof(string), mirrorElement)
            : null;
    }

    /// <summary>
    /// The type the mirror must use for a legacy property of <paramref name="legacy"/>, or null when there is none.
    /// </summary>
    private static Type? ExpectedMirrorType(
        Type legacy,
        string context,
        List<string> errors,
        Action<Type, Type> addPair
    )
    {
        if (Nullable.GetUnderlyingType(legacy) is { } underlying)
        {
            return ExpectedMirrorType(underlying, context, errors, addPair) is { } mirror
                ? typeof(Nullable<>).MakeGenericType(mirror)
                : null;
        }

        if (legacy.IsPrimitive || legacy.IsEnum || _leafTypes.Contains(legacy) || _sharedTypes.Contains(legacy))
        {
            return legacy;
        }

        if (legacy == typeof(object))
        {
            // The parser fills object values, those of UnmappedProperties, with JSON, or null for a JSON null
            return typeof(JsonElement?);
        }

        if (GetListElementType(legacy) is { } element)
        {
            return ExpectedMirrorType(element, context + "[]", errors, addPair) is { } mirrorElement
                ? typeof(ImmutableArray<>).MakeGenericType(mirrorElement)
                : null;
        }

        if (GetDictionaryTypes(legacy) is { } dictionary)
        {
            foreach (var property in legacy.GetProperties(BindingFlags.Instance | BindingFlags.Public))
            {
                if (property.DeclaringType != dictionary.Definition)
                {
                    errors.Add($"{legacy.FullName}.{property.Name}, reached from {context}, is not mirrored");
                }
            }
            var key = ExpectedMirrorType(dictionary.Key, context + ".Keys", errors, addPair);
            var value = ExpectedMirrorType(dictionary.Value, context + ".Values", errors, addPair);
            return key is null || value is null
                ? null
                : typeof(Immutable.ImmutableOrderedDictionary<,>).MakeGenericType(key, value);
        }

        if (legacy.IsClass && (legacy.Assembly == _storageAssembly || legacy.Assembly == _coreAssembly))
        {
            var mirrorName = $"{MirrorNamespace}.{legacy.Name}";
            if (_coreAssembly.GetType(mirrorName) is not { } mirror)
            {
                errors.Add($"{legacy.FullName}, reached from {context}, has no mirror type {mirrorName}");
                return null;
            }

            addPair(legacy, mirror);
            return mirror;
        }

        errors.Add($"{Describe(legacy)}, reached from {context}, has no rule for its mirror type");
        return null;
    }

    private static Type? GetListElementType(Type type)
    {
        if (type.IsArray)
        {
            return type.GetElementType();
        }

        return type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>)
            ? type.GetGenericArguments()[0]
            : null;
    }

    private static (Type Definition, Type Key, Type Value)? GetDictionaryTypes(Type type)
    {
        for (var current = type; current is not null; current = current.BaseType)
        {
            if (current.IsGenericType && current.GetGenericTypeDefinition() == typeof(Dictionary<,>))
            {
                var arguments = current.GetGenericArguments();
                return (current, arguments[0], arguments[1]);
            }
        }

        return null;
    }

    /// <summary>
    /// The public instance properties by name, including inherited ones. A property hidden with <c>new</c> is
    /// replaced by the one that hides it.
    /// </summary>
    internal static Dictionary<string, PropertyInfo> GetProperties(Type type) =>
        type.GetProperties(BindingFlags.Instance | BindingFlags.Public)
            .Where(p => p.GetIndexParameters().Length == 0)
            .GroupBy(p => p.Name)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(p => Depth(p.DeclaringType)).First());

    private static int Depth(Type? type)
    {
        int depth = 0;
        for (; type is not null; type = type.BaseType)
        {
            depth++;
        }

        return depth;
    }

    private static bool IsNullable(PropertyInfo property) =>
        property.PropertyType.IsValueType
            ? Nullable.GetUnderlyingType(property.PropertyType) is not null
            : _nullability.Create(property).ReadState != NullabilityState.NotNull;

    private static IEnumerable<Type> GetMirrorTypes() =>
        _coreAssembly
            .GetTypes()
            .Where(t =>
                t.Namespace == MirrorNamespace
                && !(t.IsAbstract && t.IsSealed)
                && !t.IsNested
                && !_supportTypes.Contains(t)
                && t.GetCustomAttribute<CompilerGeneratedAttribute>() is null
            );

    private static bool IsImmutableType(Type type)
    {
        if (Nullable.GetUnderlyingType(type) is { } underlying)
        {
            type = underlying;
        }

        if (type.IsPrimitive || type.IsEnum || _leafTypes.Contains(type) || _sharedTypes.Contains(type))
        {
            return true;
        }

        if (type.IsGenericType)
        {
            var definition = type.GetGenericTypeDefinition();
            return (
                    definition == typeof(ImmutableArray<>)
                    || definition == typeof(Immutable.ImmutableOrderedDictionary<,>)
                ) && type.GetGenericArguments().All(IsImmutableType);
        }

        return GetMirrorTypes().Contains(type);
    }

    private static string Describe(PropertyInfo property) => Describe(property.PropertyType, IsNullable(property));

    private static string Describe(Type type, bool nullable) =>
        Describe(type) + (nullable && !type.IsValueType ? "?" : "");

    private static string Describe(Type type)
    {
        if (Nullable.GetUnderlyingType(type) is { } underlying)
        {
            return Describe(underlying) + "?";
        }

        if (!type.IsGenericType)
        {
            return type.Name;
        }

        var name = type.Name[..type.Name.IndexOf('`', StringComparison.Ordinal)];
        return $"{name}<{string.Join(", ", type.GetGenericArguments().Select(Describe))}>";
    }
}
