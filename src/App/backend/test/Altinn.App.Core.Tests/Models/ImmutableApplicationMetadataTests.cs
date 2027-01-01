using System.Collections;
using System.Collections.Immutable;
using System.Reflection;
using System.Text.Json;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Models;
using Altinn.App.Core.Models.Immutable.Utils;
using Altinn.App.Core.Tests.TestUtils;
using Altinn.Platform.Storage.Interface.Models;
using Newtonsoft.Json;
using Immutable = Altinn.App.Core.Models.Immutable;

namespace Altinn.App.Core.Tests.Models;

public class ImmutableApplicationMetadataTests
{
    private static readonly JsonSerializerOptions _indented = new() { WriteIndented = true };

    /// <summary>
    /// Every application metadata file in the test projects, relative to the test folder.
    /// </summary>
    public static TheoryData<string> MetadataFiles() => new(GetMetadataFiles());

    private static IEnumerable<string> GetMetadataFiles()
    {
        var testRoot = TestRoot();
        var files = Directory
            .EnumerateFiles(
                Path.Join(testRoot, "Altinn.App.Core.Tests", "Internal", "App", "TestData", "AppMetadata"),
                "*.json"
            )
            .Concat(
                Directory
                    .EnumerateFiles(testRoot, "applicationmetadata.json", SearchOption.AllDirectories)
                    .Where(f => Path.GetFileName(Path.GetDirectoryName(f)) == "config")
                    .Where(f => !f.Split(Path.DirectorySeparatorChar).Any(d => d is "bin" or "obj"))
            )
            .Select(f => Path.GetRelativePath(testRoot, f).Replace(Path.DirectorySeparatorChar, '/'))
            .Order(StringComparer.Ordinal);
        return files;
    }

    [Fact]
    public void MetadataFiles_FindsTheTestApps()
    {
        var files = GetMetadataFiles().ToList();

        Assert.Contains(
            "Altinn.App.Core.Tests/Internal/App/TestData/AppMetadata/every-property.applicationmetadata.json",
            files
        );
        Assert.Contains(files, f => f.StartsWith("Altinn.App.Api.Tests/", StringComparison.Ordinal));
        Assert.True(files.Count > 20, $"Found only {files.Count} files");
    }

    [Theory]
    [MemberData(nameof(MetadataFiles))]
    public void ToLegacy_SerializesLikeTheParser(string file)
    {
        var appFiles = new AppFiles(applicationMetadata: File.ReadAllBytes(Path.Join(TestRoot(), file)));

        ApplicationMetadata expected;
        try
        {
            expected = ApplicationMetadataParser.Parse(appFiles);
        }
        catch (ApplicationConfigException e)
        {
            var exception = Assert.Throws<ApplicationConfigException>(() =>
                Immutable.ApplicationMetadata.Parse(appFiles)
            );
            Assert.Equal(e.Message, exception.Message);
            return;
        }

        var immutable = Immutable.ApplicationMetadata.Parse(appFiles);
        var first = immutable.ToLegacy();
        var second = immutable.ToLegacy();

        Assert.NotSame(first, second);
        // The mirror leaves out what is not configuration, so the copy has the defaults of a new object and the rest
        // must match
        var defaults = new ApplicationMetadata(expected.Id);
        foreach (
            var property in ImmutableApplicationMetadataSyncTests.NotMirroredProperties(typeof(ApplicationMetadata))
        )
        {
            Assert.Equal(property.GetValue(defaults), property.GetValue(first));
            property.SetValue(expected, property.GetValue(defaults));
        }
        var dataTypeDefaults = new DataType();
        foreach (var property in ImmutableApplicationMetadataSyncTests.NotMirroredProperties(typeof(DataType)))
        {
            foreach (var (expectedDataType, firstDataType) in (expected.DataTypes ?? []).Zip(first.DataTypes ?? []))
            {
                if (expectedDataType is null || firstDataType is null)
                {
                    continue;
                }
                Assert.Equal(property.GetValue(dataTypeDefaults), property.GetValue(firstDataType));
                property.SetValue(expectedDataType, property.GetValue(dataTypeDefaults));
            }
        }
        // A missing collection comes back empty, except where null means something else
        NormalizeNullCollections(expected);
        Assert.Equal(
            System.Text.Json.JsonSerializer.Serialize(expected, _indented),
            System.Text.Json.JsonSerializer.Serialize(first, _indented)
        );
        Assert.Equal(
            JsonConvert.SerializeObject(expected, Formatting.Indented),
            JsonConvert.SerializeObject(first, Formatting.Indented)
        );
        Assert.Equal(expected.AppIdentifier, first.AppIdentifier);
        Assert.Equal(
            expected.OnEntry?.InstanceSelection?.DefaultSelectedOption,
            first.OnEntry?.InstanceSelection?.DefaultSelectedOption
        );
    }

    [Theory]
    [MemberData(nameof(MetadataFiles))]
    public void Parse_NoCollectionIsDefault(string file)
    {
        var appFiles = new AppFiles(applicationMetadata: File.ReadAllBytes(Path.Join(TestRoot(), file)));
        Immutable.ApplicationMetadata immutable;
        try
        {
            immutable = Immutable.ApplicationMetadata.Parse(appFiles);
        }
        catch (ApplicationConfigException)
        {
            return;
        }

        AssertNoDefaultCollections(immutable, "ApplicationMetadata");
    }

    [Fact]
    public void From_AMissingCollectionComesBackEmpty()
    {
        var legacy = new ApplicationMetadata("ttd/app")
        {
            Org = "ttd",
            DataTypes =
            [
                new DataType
                {
                    Id = "a",
                    EnabledFileAnalysers = null,
                    EnabledFileValidators = null,
                },
            ],
            EFormidling = new EFormidlingContract(),
            OnEntry = new OnEntry { InstanceSelection = new InstanceSelection() },
            MessageBoxConfig = new MessageBoxConfig { HideSettings = new HideSettings() },
            CopyInstanceSettings = new CopyInstanceSettings(),
            Access = new AppMetadataAccess(),
        };

        var immutable = Immutable.ApplicationMetadata.From(legacy);

        AssertNoDefaultCollections(immutable, "ApplicationMetadata");
        var copy = immutable.ToLegacy();
        Assert.Empty(copy.DataTypes[0].EnabledFileAnalysers);
        Assert.Empty(copy.Title);
        Assert.Empty(copy.CopyInstanceSettings.ExcludedDataFields);
        // Null means something else than empty for these, so null stays null
        Assert.Null(immutable.DataTypes["a"].AllowedContentTypes);
        Assert.Null(copy.DataTypes[0].AllowedContentTypes);
        Assert.Null(immutable.OnEntry!.InstanceSelection!.RowsPerPageOptions);
        Assert.Null(copy.OnEntry!.InstanceSelection!.RowsPerPageOptions);
        NormalizeNullCollections(legacy);
        Assert.Equal(JsonConvert.SerializeObject(legacy), JsonConvert.SerializeObject(copy));
    }

    [Fact]
    public void AppIdentifier_IsMadeOnceFromTheId()
    {
        var immutable = Immutable.ApplicationMetadata.Parse(Load("every-property.applicationmetadata.json"));

        Assert.Same(immutable.AppIdentifier, immutable.AppIdentifier);
        Assert.Equal(new AppIdentifier(immutable.Id), immutable.AppIdentifier);
    }

    [Fact]
    public void ToLegacy_ReturnsANewObjectOnEveryCall()
    {
        var immutable = Immutable.ApplicationMetadata.Parse(Load("every-property.applicationmetadata.json"));
        var dataType = immutable.DataTypes["model"];

        Assert.NotSame(immutable.ToLegacy(), immutable.ToLegacy());
        Assert.NotSame(dataType.ToLegacy(), dataType.ToLegacy());
    }

    [Fact]
    public void ToLegacy_ReturnsCopiesThatDoNotShareState()
    {
        var immutable = Immutable.ApplicationMetadata.Parse(Load("every-property.applicationmetadata.json"));
        var expected = JsonConvert.SerializeObject(immutable.ToLegacy());

        var changed = immutable.ToLegacy();
        changed.Id = "ttd/changed";
        changed.Title["nb"] = "Endret";
        changed.DataTypes.RemoveAt(1);
        changed.DataTypes[0].AllowedContentTypes.Add("text/plain");
        changed.DataTypes[0].AppLogic.ShadowFields.Prefix = "changed";
        changed.DataTypes[0].Description["nb"] = "Endret";
        changed.OnEntry!.InstanceSelection!.RowsPerPageOptions!.Add(100);
        changed.MessageBoxConfig.HideSettings.HideOnTask.Clear();
        changed.Keywords[0].Word = "changed";
        changed.Features!["new"] = true;
        changed.ExternalApiIds![0] = "changed";
        changed.Access.RightDescription["nb"] = "Endret";
        changed.UnmappedProperties!.Clear();

        Assert.Equal(expected, JsonConvert.SerializeObject(immutable.ToLegacy()));
        Assert.Equal("ttd/every-property", immutable.Id);
    }

    [Fact]
    public void From_CopiesSoChangesToTheSourceDoNotShow()
    {
        var source = ApplicationMetadataParser.Parse(Load("every-property.applicationmetadata.json"));
        var immutable = Immutable.ApplicationMetadata.From(source);
        var expected = JsonConvert.SerializeObject(immutable.ToLegacy());

        source.Title["nb"] = "Endret";
        source.DataTypes[0].AllowedContentTypes.Add("text/plain");
        source.DataTypes[0].Description.Add("se", "Endret");
        source.Access.RightDescription.Clear();
        source.UnmappedProperties!["added"] = "value";

        Assert.Equal(expected, JsonConvert.SerializeObject(immutable.ToLegacy()));
        Assert.Equal("Tittel", immutable.Title["nb"]);
    }

    [Fact]
    public void Parse_KeepsTheOrderOfDictionariesAndTheUnmappedProperties()
    {
        var immutable = Immutable.ApplicationMetadata.Parse(Load("every-property.applicationmetadata.json"));

        Assert.Equal<string>(["nn", "en", "nb"], immutable.Title.Keys);
        Assert.Equal<string>(["unmappedObject", "unmappedNull", "unmappedNumber"], immutable.UnmappedProperties.Keys);
        Assert.Equal("1.50", immutable.UnmappedProperties["unmappedNumber"]?.GetRawText());
        Assert.Null(immutable.UnmappedProperties["unmappedNull"]);
    }

    [Fact]
    public void Parse_KeepsNullsAndEmptyLists()
    {
        var immutable = Immutable.ApplicationMetadata.Parse(Load("minimal-nulls.applicationmetadata.json"));
        var copy = immutable.ToLegacy();

        var dataTypes = immutable.DataTypes;
        Assert.Equal<string>(["nulls", "empty"], immutable.DataTypes.Keys);
        // A missing list is empty, and comes back empty
        Assert.Empty(dataTypes[0].EnabledFileAnalyzers);
        Assert.Empty(copy.DataTypes[0].EnabledFileAnalysers);
        Assert.Empty(dataTypes[1].EnabledFileValidators);
        Assert.Empty(immutable.Title);
        Assert.Empty(copy.Title);
        // Except where null means something else than empty
        Assert.Null(dataTypes[0].AllowedContentTypes);
        Assert.Null(copy.DataTypes[0].AllowedContentTypes);
        Assert.Empty(dataTypes[1].AllowedContentTypes!.Value);
        Assert.Empty(copy.DataTypes[1].AllowedContentTypes);
        Assert.Null(immutable.OnEntry!.InstanceSelection!.RowsPerPageOptions);
        Assert.Empty(immutable.DataFields);
        Assert.Null(immutable.ValidTo);
        Assert.Null(immutable.ApiScopes!.ServiceOwners);
    }

    [Fact]
    public void InstanceSelection_DefaultSelectedOptionFollowsDefaultRowsPerPageWhenTheFileHasNone()
    {
        var appFiles = new AppFiles(
            applicationMetadata: System.Text.Encoding.UTF8.GetBytes(
                """{ "id": "ttd/app", "org": "ttd", "onEntry": { "instanceSelection": { "defaultRowsPerPage": 10 } } }"""
            )
        );
        var immutable = Immutable.ApplicationMetadata.Parse(appFiles);
        Assert.Equal(10, immutable.OnEntry!.InstanceSelection!.DefaultSelectedOption);

        var selection = immutable.ToLegacy().OnEntry!.InstanceSelection!;
        selection.DefaultRowsPerPage = 25;

        Assert.Equal(25, selection.DefaultSelectedOption);
    }

    [Theory]
    [InlineData("""["org:ttd"]""")]
    [InlineData("""["app:owned"]""")]
    public void Parse_RejectsTheMisspelledAllowedContributers(string contributers)
    {
        var appFiles = new AppFiles(
            applicationMetadata: System.Text.Encoding.UTF8.GetBytes(
                $$"""{ "id": "ttd/app", "org": "ttd", "dataTypes": [{ "id": "model", "allowedContributers": {{contributers}} }] }"""
            )
        );

        var exception = Assert.Throws<ApplicationConfigException>(() => Immutable.ApplicationMetadata.Parse(appFiles));

        Assert.Equal(
            "Data type 'model' has allowedContributers, a misspelling that this version of the app backend no longer "
                + "supports. Rename it to allowedContributors, and merge the values if both are set.",
            exception.Message
        );
    }

    [Fact]
    public void From_RejectsTheMisspelledAllowedContributersOnAnObjectBuiltInCode()
    {
#pragma warning disable CS0618 // The misspelling under test
        var legacy = new ApplicationMetadata("ttd/app")
        {
            Org = "ttd",
            DataTypes = [new DataType { Id = "model", AllowedContributers = ["org:ttd"] }],
        };
#pragma warning restore CS0618

        Assert.Throws<ApplicationConfigException>(() => Immutable.ApplicationMetadata.From(legacy));
    }

    [Fact]
    public void From_AcceptsAnEmptyMisspelledAllowedContributers()
    {
#pragma warning disable CS0618 // The misspelling under test
        var legacy = new ApplicationMetadata("ttd/app")
        {
            Org = "ttd",
            DataTypes = [new DataType { Id = "model", AllowedContributers = [] }],
        };
#pragma warning restore CS0618

        Assert.Single(Immutable.ApplicationMetadata.From(legacy).DataTypes);
    }

    [Theory]
    [InlineData(
        "dataTypes",
        """[{ "id": "a" }, { "id": "a" }]""",
        "dataTypes[1] has the id 'a', which an earlier entry in dataTypes has too."
    )]
    [InlineData("dataTypes", """[{ "id": "a" }, { "maxCount": 1 }]""", "dataTypes[1] has no id.")]
    [InlineData("dataTypes", """[null]""", "dataTypes[0] is null.")]
    [InlineData(
        "dataFields",
        """[{ "id": "x", "path": "a" }, { "id": "x", "path": "b" }]""",
        "dataFields[1] has the id 'x', which an earlier entry in dataFields has too."
    )]
    [InlineData("presentationFields", """[{ "path": "a" }]""", "presentationFields[0] has no id.")]
    public void Parse_RejectsEntriesWithoutAUniqueId(string list, string entries, string message)
    {
        var appFiles = new AppFiles(
            applicationMetadata: System.Text.Encoding.UTF8.GetBytes(
                $$"""{ "id": "ttd/app", "org": "ttd", "{{list}}": {{entries}} }"""
            )
        );

        var exception = Assert.Throws<ApplicationConfigException>(() => Immutable.ApplicationMetadata.Parse(appFiles));

        Assert.Equal(message, exception.Message);
    }

    [Theory]
    [InlineData("""{ "id": "ttd/app" }""", "org is missing or null.")]
    [InlineData("""{ "id": "ttd/app", "org": null }""", "org is missing or null.")]
    [InlineData(
        """{ "id": "ttd/app", "org": "ttd", "altinnNugetVersion": null }""",
        "altinnNugetVersion is missing or null."
    )]
    [InlineData("""{ "id": "ttd/app", "org": "ttd", "keywords": [null] }""", "keywords[0] is null.")]
    [InlineData(
        """{ "id": "ttd/app", "org": "ttd", "contactPoints": [{ "email": "a@b.no" }, null] }""",
        "contactPoints[1] is null."
    )]
    public void Parse_RejectsNullWhereTheCopyCannotHaveIt(string json, string message)
    {
        var appFiles = new AppFiles(applicationMetadata: System.Text.Encoding.UTF8.GetBytes(json));

        var exception = Assert.Throws<ApplicationConfigException>(() => Immutable.ApplicationMetadata.Parse(appFiles));

        Assert.Equal(message, exception.Message);
    }

    [Fact]
    public void Parse_KeepsTheOrderOfDataTypesById()
    {
        var appFiles = new AppFiles(
            applicationMetadata: System.Text.Encoding.UTF8.GetBytes(
                """{ "id": "ttd/app", "org": "ttd", "dataTypes": [{ "id": "c" }, { "id": "a" }, { "id": "b" }] }"""
            )
        );

        var immutable = Immutable.ApplicationMetadata.Parse(appFiles);

        Assert.Equal<string>(["c", "a", "b"], immutable.DataTypes.Keys);
        Assert.Equal("a", immutable.DataTypes["a"].Id);
        Assert.Equal(["c", "a", "b"], immutable.ToLegacy().DataTypes.Select(d => d.Id));
    }

    [Fact]
    public void Parse_InvalidFileThrowsApplicationConfigException()
    {
        Assert.Throws<ApplicationConfigException>(() =>
            Immutable.ApplicationMetadata.Parse(Load("invalid.applicationmetadata.json"))
        );
    }

    /// <summary>
    /// Reads every public property of the mirror and the mirrors it holds, and fails on a default
    /// <see cref="ImmutableArray{T}"/> or a null dictionary.
    /// </summary>
    private static void AssertNoDefaultCollections(object mirror, string path)
    {
        foreach (var property in mirror.GetType().GetProperties(BindingFlags.Instance | BindingFlags.Public))
        {
            var type = property.PropertyType;
            var value = property.GetValue(mirror);
            var propertyPath = $"{path}.{property.Name}";
            if (
                Nullable.GetUnderlyingType(type) is { IsGenericType: true } nullableArray
                && nullableArray.GetGenericTypeDefinition() == typeof(ImmutableArray<>)
            )
            {
                // Null means something for a nullable array; a value must still not be default
                if (value is not null)
                {
                    var isDefaultValue = (bool)
                        nullableArray.GetProperty(nameof(ImmutableArray<int>.IsDefault))!.GetValue(value)!;
                    Assert.False(isDefaultValue, $"{propertyPath} is a default ImmutableArray");
                }
            }
            else if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(ImmutableArray<>))
            {
                var isDefault = (bool)type.GetProperty(nameof(ImmutableArray<int>.IsDefault))!.GetValue(value)!;
                Assert.False(isDefault, $"{propertyPath} is a default ImmutableArray");
                var index = 0;
                foreach (var item in (IEnumerable)value!)
                {
                    if (item is not null && item.GetType().Namespace == typeof(Immutable.ApplicationMetadata).Namespace)
                    {
                        AssertNoDefaultCollections(item, $"{propertyPath}[{index}]");
                    }
                    index++;
                }
            }
            else if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(ImmutableOrderedDictionary<,>))
            {
                Assert.True(value is not null, $"{propertyPath} is null");
                foreach (var item in (IEnumerable)value)
                {
                    var entryValue = item.GetType().GetProperty("Value")!.GetValue(item);
                    if (entryValue?.GetType().Namespace == typeof(Immutable.ApplicationMetadata).Namespace)
                    {
                        AssertNoDefaultCollections(entryValue!, $"{propertyPath}[]");
                    }
                }
            }
            else if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(ImmutableKeyedList<,>))
            {
                Assert.True(value is not null, $"{propertyPath} is null");
                var index = 0;
                foreach (var item in (IEnumerable)value)
                {
                    AssertNoDefaultCollections(item, $"{propertyPath}[{index}]");
                    index++;
                }
            }
            else if (value is not null && type.Namespace == typeof(Immutable.ApplicationMetadata).Namespace)
            {
                AssertNoDefaultCollections(value, propertyPath);
            }
        }
    }

    /// <summary>
    /// Replaces each null collection in a legacy object, and the objects it holds, with an empty one, except the lists
    /// where null means something else, the way the mirror copies them back.
    /// </summary>
    private static void NormalizeNullCollections(object legacy)
    {
        foreach (var property in legacy.GetType().GetProperties(BindingFlags.Instance | BindingFlags.Public))
        {
            if (
                property.GetIndexParameters().Length > 0
                || property.SetMethod is not { IsPublic: true }
                || ImmutableApplicationMetadataSyncTests
                    .NotMirroredProperties(legacy.GetType())
                    .Any(p => p.Name == property.Name)
            )
            {
                continue;
            }

            var type = property.PropertyType;
            var value = property.GetValue(legacy);
            var isList = type.IsArray || (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>));
            var isDictionary = typeof(IDictionary).IsAssignableFrom(type);
            if (isList || isDictionary)
            {
                var nullMeansSomething = ImmutableApplicationMetadataSyncTests.NullableLists.ContainsKey(
                    (legacy.GetType(), property.Name)
                );
                if (value is null && !nullMeansSomething)
                {
                    property.SetValue(
                        legacy,
                        type.IsArray ? Array.CreateInstance(type.GetElementType()!, 0) : Activator.CreateInstance(type)
                    );
                }
                else if (isList && value is IEnumerable items)
                {
                    foreach (var item in items)
                    {
                        if (item is not null && IsLegacyModel(item.GetType()))
                        {
                            NormalizeNullCollections(item);
                        }
                    }
                }
            }
            else if (value is not null && IsLegacyModel(type))
            {
                NormalizeNullCollections(value);
            }
        }
    }

    private static bool IsLegacyModel(Type type) =>
        type.IsClass
        && type != typeof(string)
        && type != typeof(AppIdentifier)
        && (type.Assembly == typeof(Application).Assembly || type.Assembly == typeof(ApplicationMetadata).Assembly);

    private static AppFiles Load(string name) =>
        new(
            applicationMetadata: File.ReadAllBytes(
                Path.Join(PathUtils.GetCoreTestsPath(), "Internal", "App", "TestData", "AppMetadata", name)
            )
        );

    private static string TestRoot() => Path.GetDirectoryName(PathUtils.GetCoreTestsPath())!;
}
