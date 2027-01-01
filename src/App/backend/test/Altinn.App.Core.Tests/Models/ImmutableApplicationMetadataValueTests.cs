using System.Collections;
using System.Collections.Immutable;
using System.Reflection;
using System.Text.Json;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Models;
using Altinn.App.Core.Tests.TestUtils;
using Altinn.Platform.Storage.Interface.Models;
using Immutable = Altinn.App.Core.Models.Immutable;

namespace Altinn.App.Core.Tests.Models;

/// <summary>
/// Compares every property of the mirror with the legacy value it was copied from, so a copy that drops or swaps a
/// property fails, and checks that the test data sets every property, so a new one cannot go untested.
/// </summary>
public class ImmutableApplicationMetadataValueTests
{
    private static readonly Assembly _storageAssembly = typeof(Application).Assembly;
    private static readonly Assembly _coreAssembly = typeof(ApplicationMetadata).Assembly;

    /// <summary>
    /// Legacy properties that the file cannot set, with the reason.
    /// </summary>
    private static readonly Dictionary<(Type Type, string Property), string> _notInTheFile = new()
    {
        [(typeof(ApplicationMetadata), nameof(ApplicationMetadata.AppIdentifier))] = "derived from Id",
        [(typeof(ApplicationMetadata), nameof(ApplicationMetadata.UnmappedProperties))] =
            "holds the properties no other property has, so it has no name in the file",
        // Named by string, since nameof an obsolete member warns
        [(typeof(DataType), "AllowedContributers")] =
            "a misspelling the app backend refuses, so the file cannot have it; the mirror does not copy it",
    };

    public static TheoryData<string> MetadataFiles() => ImmutableApplicationMetadataTests.MetadataFiles();

    [Theory]
    [MemberData(nameof(MetadataFiles))]
    public void EveryMirrorProperty_HasTheValueItWasCopiedFrom(string file)
    {
        var appFiles = new AppFiles(applicationMetadata: File.ReadAllBytes(Path.Join(TestRoot(), file)));
        ApplicationMetadata legacy;
        Immutable.ApplicationMetadata mirror;
        try
        {
            legacy = ApplicationMetadataParser.Parse(appFiles);
            mirror = Immutable.ApplicationMetadata.From(legacy);
        }
        catch (ApplicationConfigException)
        {
            return;
        }

        var differences = new List<string>();
        Compare(legacy, mirror, "ApplicationMetadata", differences);

        Assert.True(differences.Count == 0, string.Join(Environment.NewLine, differences));
    }

    [Fact]
    public void EveryPropertyTestData_SetsEveryProperty()
    {
        var path = Path.Join(
            PathUtils.GetCoreTestsPath(),
            "Internal",
            "App",
            "TestData",
            "AppMetadata",
            "every-property.applicationmetadata.json"
        );
        var bytes = File.ReadAllBytes(path);
        var legacy = ApplicationMetadataParser.Parse(new AppFiles(applicationMetadata: bytes));
        using var document = JsonDocument.Parse(bytes, AppFileJson.DocumentOptions);

        var missing = new List<string>();
        FindUnset(legacy, document.RootElement, "ApplicationMetadata", missing);

        Assert.True(missing.Count == 0, string.Join(Environment.NewLine, missing));
        Assert.NotEmpty(legacy.UnmappedProperties!);
    }

    /// <summary>
    /// Lists every legacy property that the file leaves out, sets to null, to an empty collection or, except for a
    /// boolean, to its default. A boolean counts as set when the file has it, since siblings need both values to tell
    /// a swap.
    /// </summary>
    private static void FindUnset(object legacy, JsonElement json, string path, List<string> missing)
    {
        var type = legacy.GetType();
        var defaults = Activator.CreateInstance(type, CreateArguments(type));
        foreach (var (name, property) in ImmutableApplicationMetadataSyncTests.GetProperties(type))
        {
            if (_notInTheFile.ContainsKey((type, name)))
            {
                continue;
            }

            var propertyPath = $"{path}.{name}";
            if (!TryGetPropertyIgnoringCase(json, name, out var jsonValue) || jsonValue.ValueKind == JsonValueKind.Null)
            {
                missing.Add($"{propertyPath} is not set in the file");
                continue;
            }

            var value = property.GetValue(legacy);
            if (value is IEnumerable collection and not string)
            {
                var items = collection.Cast<object?>().ToList();
                if (items.Count == 0)
                {
                    missing.Add($"{propertyPath} is empty");
                    continue;
                }

                if (value is not IDictionary && jsonValue.ValueKind == JsonValueKind.Array)
                {
                    var jsonItems = jsonValue.EnumerateArray().ToList();
                    for (var i = 0; i < items.Count; i++)
                    {
                        if (items[i] is { } item && IsLegacyModel(item.GetType()))
                        {
                            FindUnset(item, jsonItems[i], $"{propertyPath}[{i}]", missing);
                        }
                    }
                }
            }
            else if (value is not null && IsLegacyModel(property.PropertyType))
            {
                FindUnset(value, jsonValue, propertyPath, missing);
            }
            else if (property.PropertyType != typeof(bool) && Equals(value, property.GetValue(defaults)))
            {
                missing.Add($"{propertyPath} is its default, {value ?? "null"}");
            }
        }
    }

    /// <summary>
    /// Compares each property of a legacy object with its mirror, the way the sync test pairs them.
    /// </summary>
    private static void Compare(object legacy, object mirror, string path, List<string> differences)
    {
        var legacyType = legacy.GetType();
        var mirrorProperties = ImmutableApplicationMetadataSyncTests.GetProperties(mirror.GetType());
        foreach (var (name, legacyProperty) in ImmutableApplicationMetadataSyncTests.GetProperties(legacyType))
        {
            if (ImmutableApplicationMetadataSyncTests.IsNotMirrored(legacyType, name))
            {
                continue;
            }

            var mirrorName = ImmutableApplicationMetadataSyncTests.Renamed.GetValueOrDefault((legacyType, name), name);
            var propertyPath = $"{path}.{mirrorName}";
            if (!mirrorProperties.TryGetValue(mirrorName, out var mirrorProperty))
            {
                differences.Add($"{propertyPath} is missing");
                continue;
            }

            var legacyValue = legacyProperty.GetValue(legacy);
            if (
                legacy is Altinn.Platform.Storage.Interface.Models.PartyTypesAllowed
                {
                    BankruptcyEstate: false,
                    Organisation: false,
                    Person: false,
                    SubUnit: false,
                }
            )
            {
                // A file that sets no party type allows every party
                legacyValue = true;
            }
            var mirrorValue = mirrorProperty.GetValue(mirror);
            if (ImmutableApplicationMetadataSyncTests.KeyedLists.TryGetValue((legacyType, name), out var idProperty))
            {
                CompareKeyed((IEnumerable?)legacyValue, mirrorValue, idProperty, propertyPath, differences);
            }
            else if (ImmutableApplicationMetadataSyncTests.NullableLists.ContainsKey((legacyType, name)))
            {
                if (legacyValue is null || mirrorValue is null)
                {
                    if (legacyValue is not null || mirrorValue is not null)
                    {
                        differences.Add(
                            $"{propertyPath} is {mirrorValue ?? "null"}, but the legacy value is {legacyValue ?? "null"}"
                        );
                    }
                }
                else
                {
                    CompareValues(legacyValue, mirrorValue, propertyPath, differences);
                }
            }
            else
            {
                CompareValues(legacyValue, mirrorValue, propertyPath, differences);
            }
        }
    }

    private static void CompareKeyed(
        IEnumerable? legacy,
        object? mirror,
        string idProperty,
        string path,
        List<string> differences
    )
    {
        var legacyItems = legacy?.Cast<object>().ToList() ?? [];
        var entries = ((IEnumerable)mirror!).Cast<object>().ToList();
        var keys = ((IEnumerable)mirror!.GetType().GetProperty("Keys")!.GetValue(mirror)!).Cast<string>().ToList();
        if (legacyItems.Count != entries.Count)
        {
            differences.Add($"{path} has {entries.Count} entries, but the legacy list has {legacyItems.Count}");
            return;
        }

        for (var i = 0; i < entries.Count; i++)
        {
            var key = keys[i];
            var value = entries[i];
            var legacyId = legacyItems[i].GetType().GetProperty(idProperty)!.GetValue(legacyItems[i]);
            var valueId = value.GetType().GetProperty(idProperty)!.GetValue(value);
            if (key != (string?)legacyId || key != (string?)valueId)
            {
                differences.Add(
                    $"{path}[{i}] has the key '{key}' and the {idProperty} '{valueId}', but the legacy {idProperty} is '{legacyId}'"
                );
            }

            Compare(legacyItems[i], value, $"{path}['{key}']", differences);
        }
    }

    private static void CompareValues(object? legacy, object? mirror, string path, List<string> differences)
    {
        if (legacy is not null && IsLegacyModel(legacy.GetType()))
        {
            if (mirror is null)
            {
                differences.Add($"{path} is null, but the legacy value is not");
                return;
            }

            Compare(legacy, mirror, path, differences);
            return;
        }

        if (
            legacy is null
            && mirror is not null and not IEnumerable
            && mirror.GetType().Namespace == typeof(Immutable.DataType).Namespace
        )
        {
            differences.Add($"{path} is set, but the legacy value is null");
            return;
        }

        if (mirror is IEnumerable mirrorItems and not string)
        {
            // A missing collection is empty in the mirror
            var legacyList = ((IEnumerable?)legacy)?.Cast<object?>().ToList() ?? [];
            var mirrorList = mirrorItems.Cast<object?>().ToList();
            if (legacyList.Count != mirrorList.Count)
            {
                differences.Add($"{path} has {mirrorList.Count} items, but the legacy value has {legacyList.Count}");
                return;
            }

            for (var i = 0; i < mirrorList.Count; i++)
            {
                if (
                    mirrorList[i] is { } item
                    && item.GetType().IsGenericType
                    && item.GetType().GetGenericTypeDefinition() == typeof(KeyValuePair<,>)
                )
                {
                    var legacyEntry = legacyList[i]!;
                    CompareValues(
                        legacyEntry.GetType().GetProperty("Key")!.GetValue(legacyEntry),
                        item.GetType().GetProperty("Key")!.GetValue(item),
                        $"{path}[{i}].Key",
                        differences
                    );
                    CompareValues(
                        legacyEntry.GetType().GetProperty("Value")!.GetValue(legacyEntry),
                        item.GetType().GetProperty("Value")!.GetValue(item),
                        $"{path}[{i}].Value",
                        differences
                    );
                }
                else
                {
                    CompareValues(legacyList[i], mirrorList[i], $"{path}[{i}]", differences);
                }
            }

            return;
        }

        if (legacy is JsonElement || mirror is JsonElement)
        {
            // UnmappedProperties: the mirror holds the parser's JSON
            var legacyJson = legacy is JsonElement l ? l.GetRawText() : JsonSerializer.Serialize(legacy);
            var mirrorJson = mirror is JsonElement m ? m.GetRawText() : JsonSerializer.Serialize(mirror);
            if (legacyJson != mirrorJson)
            {
                differences.Add($"{path} is {mirrorJson}, but the legacy value is {legacyJson}");
            }

            return;
        }

        if (!Equals(legacy, mirror))
        {
            differences.Add($"{path} is {mirror ?? "null"}, but the legacy value is {legacy ?? "null"}");
        }
    }

    private static bool TryGetPropertyIgnoringCase(JsonElement json, string name, out JsonElement value)
    {
        if (json.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in json.EnumerateObject())
            {
                if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    value = property.Value;
                    return true;
                }
            }
        }

        value = default;
        return false;
    }

    private static object?[] CreateArguments(Type type) => type == typeof(ApplicationMetadata) ? ["ttd/default"] : [];

    private static bool IsLegacyModel(Type type) =>
        type.IsClass
        && type != typeof(string)
        && type != typeof(AppIdentifier)
        && !typeof(IEnumerable).IsAssignableFrom(type)
        && (type.Assembly == _storageAssembly || type.Assembly == _coreAssembly)
        && type.Namespace != typeof(Immutable.DataType).Namespace;

    private static string TestRoot() => Path.GetDirectoryName(PathUtils.GetCoreTestsPath())!;
}
