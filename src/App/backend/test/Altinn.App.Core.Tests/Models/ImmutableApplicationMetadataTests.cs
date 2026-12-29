using System.Collections;
using System.Collections.Immutable;
using System.Reflection;
using System.Text.Json;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Models;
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
    public void GetLegacyApplicationMetadata_SerializesLikeTheParser(string file)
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
        var first = immutable.GetLegacyApplicationMetadata();
        var second = immutable.GetLegacyApplicationMetadata();

        Assert.NotSame(first, second);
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
    public void From_NoCollectionIsDefaultWhenEveryCollectionIsMissing()
    {
        var legacy = new ApplicationMetadata("ttd/app")
        {
            DataTypes = [new DataType { EnabledFileAnalysers = null, EnabledFileValidators = null }],
            EFormidling = new EFormidlingContract(),
            OnEntry = new OnEntry { InstanceSelection = new InstanceSelection() },
            MessageBoxConfig = new MessageBoxConfig { HideSettings = new HideSettings() },
            CopyInstanceSettings = new CopyInstanceSettings(),
            Access = new AppMetadataAccess(),
        };

        var immutable = Immutable.ApplicationMetadata.From(legacy);

        AssertNoDefaultCollections(immutable, "ApplicationMetadata");
        Assert.Equal(
            JsonConvert.SerializeObject(legacy),
            JsonConvert.SerializeObject(immutable.GetLegacyApplicationMetadata())
        );
    }

    [Fact]
    public void GetLegacyApplicationMetadata_ReturnsCopiesThatDoNotShareState()
    {
        var immutable = Immutable.ApplicationMetadata.Parse(Load("every-property.applicationmetadata.json"));
        var expected = JsonConvert.SerializeObject(immutable.GetLegacyApplicationMetadata());

        var changed = immutable.GetLegacyApplicationMetadata();
        changed.Id = "ttd/changed";
        changed.Title["nb"] = "Endret";
        changed.DataTypes.RemoveAt(1);
        changed.DataTypes[0].AllowedContentTypes.Add("text/plain");
        changed.DataTypes[0].AppLogic.ShadowFields.Prefix = "changed";
        changed.DataTypes[0].Description["nb"] = "Endret";
        changed.OnEntry!.InstanceSelection!.RowsPerPageOptions!.Add(100);
        changed.MessageBoxConfig.HideSettings.HideOnTask.Clear();
        changed.Features!["new"] = true;
        changed.ExternalApiIds![0] = "changed";
        changed.UnmappedProperties!.Clear();

        Assert.Equal(expected, JsonConvert.SerializeObject(immutable.GetLegacyApplicationMetadata()));
        Assert.Equal("ttd/every-property", immutable.Id);
    }

    [Fact]
    public void From_CopiesSoChangesToTheSourceDoNotShow()
    {
        var source = ApplicationMetadataParser.Parse(Load("every-property.applicationmetadata.json"));
        var immutable = Immutable.ApplicationMetadata.From(source);
        var expected = JsonConvert.SerializeObject(immutable.GetLegacyApplicationMetadata());

        source.Title["nb"] = "Endret";
        source.DataTypes[0].AllowedContentTypes.Add("text/plain");
        source.DataTypes[0].Description.Add("se", "Endret");
        source.Access.RightDescription.Clear();
        source.UnmappedProperties!["added"] = "value";

        Assert.Equal(expected, JsonConvert.SerializeObject(immutable.GetLegacyApplicationMetadata()));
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
        var immutable = Immutable.ApplicationMetadata.Parse(Load("every-property.applicationmetadata.json"));

        var dataTypes = immutable.DataTypes;
        Assert.Equal(3, dataTypes.Length);
        // A missing list is empty, and the round trip still writes it as null
        Assert.Empty(dataTypes[1].EnabledFileAnalysers);
        Assert.Null(immutable.GetLegacyApplicationMetadata().DataTypes[1].EnabledFileAnalysers);
        Assert.Empty(dataTypes[0].EnabledFileValidators);
        Assert.NotNull(immutable.GetLegacyApplicationMetadata().DataTypes[0].EnabledFileValidators);
        Assert.Null(dataTypes[2]);
        Assert.Empty(immutable.DataFields);
        Assert.Null(immutable.ValidTo);
        Assert.Null(immutable.ApiScopes!.ServiceOwners);
    }

    [Fact]
    public void InstanceSelection_DefaultSelectedOptionFollowsDefaultRowsPerPageWhenTheFileHasNone()
    {
        var immutable = Immutable.ApplicationMetadata.Parse(Load("every-property.applicationmetadata.json"));
        Assert.Equal(10, immutable.OnEntry!.InstanceSelection!.DefaultSelectedOption);

        var selection = immutable.GetLegacyApplicationMetadata().OnEntry!.InstanceSelection!;
        selection.DefaultRowsPerPage = 25;

        Assert.Equal(25, selection.DefaultSelectedOption);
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
            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(ImmutableArray<>))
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
            else if (
                type.IsGenericType
                && type.GetGenericTypeDefinition() == typeof(Immutable.ImmutableOrderedDictionary<,>)
            )
            {
                Assert.True(value is not null, $"{propertyPath} is null");
            }
            else if (value is not null && type.Namespace == typeof(Immutable.ApplicationMetadata).Namespace)
            {
                AssertNoDefaultCollections(value, propertyPath);
            }
        }
    }

    private static AppFiles Load(string name) =>
        new(
            applicationMetadata: File.ReadAllBytes(
                Path.Join(PathUtils.GetCoreTestsPath(), "Internal", "App", "TestData", "AppMetadata", name)
            )
        );

    private static string TestRoot() => Path.GetDirectoryName(PathUtils.GetCoreTestsPath())!;
}
