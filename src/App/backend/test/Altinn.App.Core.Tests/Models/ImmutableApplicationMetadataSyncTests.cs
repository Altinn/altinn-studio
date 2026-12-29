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
            Assert.True(property.SetMethod is null, $"{type.Name}.{property.Name} has a setter");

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

            foreach (var (name, legacyProperty) in legacyProperties)
            {
                var context = $"{legacyProperty.DeclaringType?.FullName}.{name}";
                var expected = ExpectedMirrorType(
                    legacyProperty.PropertyType,
                    context,
                    errors,
                    (l, m) =>
                    {
                        if (pairs.TryAdd(l, m))
                        {
                            queue.Enqueue((l, m));
                            if (pairs.Count(p => p.Value == m) > 1)
                            {
                                errors.Add($"{l.FullName} and another legacy type share the mirror {m.FullName}");
                            }
                        }
                    }
                );

                if (!mirrorProperties.TryGetValue(name, out var mirrorProperty))
                {
                    errors.Add(
                        $"{mirrorName} has no property {name} for {context} ({Describe(legacyProperty)}); "
                            + $"add it as {(expected is null ? "?" : Describe(expected, IsNullable(legacyProperty)))}"
                    );
                    continue;
                }

                if (expected is not null && mirrorProperty.PropertyType != expected)
                {
                    errors.Add(
                        $"{mirrorName}.{name} is {Describe(mirrorProperty.PropertyType)}, but {context} "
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
                            $"{mirrorName}.{name} is nullable, but a dictionary is empty when the file has none"
                        );
                    }
                }
                else if (expected is { IsValueType: false })
                {
                    // The mirror keeps the legacy annotation, and a property Storage does not annotate is nullable
                    if (IsNullable(legacyProperty) != IsNullable(mirrorProperty))
                    {
                        errors.Add(
                            $"{mirrorName}.{name} is {(IsNullable(mirrorProperty) ? "nullable" : "not nullable")}, "
                                + $"but {context} is {(IsNullable(legacyProperty) ? "nullable" : "not nullable")}"
                        );
                    }
                }

                var legacyObsolete = legacyProperty.GetCustomAttribute<ObsoleteAttribute>()?.Message;
                var mirrorObsolete = mirrorProperty.GetCustomAttribute<ObsoleteAttribute>()?.Message;
                if (legacyObsolete != mirrorObsolete)
                {
                    errors.Add(
                        $"{mirrorName}.{name} is marked [Obsolete(\"{mirrorObsolete}\")], but {context} is marked "
                            + $"[Obsolete(\"{legacyObsolete}\")]"
                    );
                }
            }

            foreach (var name in mirrorProperties.Keys.Except(legacyProperties.Keys))
            {
                errors.Add($"{mirrorName}.{name} has no property in {legacy.FullName} to mirror");
            }
        }

        return (pairs, errors);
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
    private static Dictionary<string, PropertyInfo> GetProperties(Type type) =>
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
