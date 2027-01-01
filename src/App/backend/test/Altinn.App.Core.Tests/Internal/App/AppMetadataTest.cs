using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Altinn.App.Core.Features.ExternalApi;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Models;
using Altinn.App.Core.Tests.TestUtils;
using Altinn.Platform.Storage.Interface.Models;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Moq;
using JsonSerializer = System.Text.Json.JsonSerializer;

namespace Altinn.App.Core.Tests.Internal.App;

public class AppMetadataTest
{
    private static readonly JsonSerializerOptions _jsonSerializerOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly string _appBasePath =
        Path.Join(PathUtils.GetCoreTestsPath(), "Internal", "App", "TestData") + Path.DirectorySeparatorChar;

    [Fact]
    public void GetApplicationMetadata_accepts_comments_and_trailing_commas_without_rewriting_source()
    {
        const string json = """
            // App metadata
            { "id": "ttd/app", "org": "ttd", "dataTypes": [], }
            """;
        var files = TestApp.Files(("config/applicationmetadata.json", json)).Load();

        var metadata = SetupAppMetadata(files).ApplicationMetadata;

        Assert.Equal("ttd/app", metadata.Id);
        Assert.Equal(json, Encoding.UTF8.GetString(files.ApplicationMetadata.Span));
    }

    [Fact]
    public async Task GetApplicationMetadata_desrializes_file_from_disk()
    {
        Dictionary<string, bool> enabledFrontendFeatures = [];

        AppFiles appFiles = GetAppFiles("AppMetadata", "default.applicationmetadata.json");

        IAppMetadata appMetadata = SetupAppMetadata(appFiles);
        ApplicationMetadata expected = new("tdd/bestilling")
        {
            // A list or dictionary the file leaves out is empty in the copy
            Description = [],
            PresentationFields = [],
            DataFields = [],
            Keywords = [],
            ContactPoints = [],
            UnmappedProperties = [],
            Id = "tdd/bestilling",
            Org = "tdd",
            Title = new Dictionary<string, string>() { { "nb", "Bestillingseksempelapp" } },
            DataTypes =
            [
                new()
                {
                    Description = [],
                    AllowedContributors = [],
                    AllowedKeysForUserDefinedMetadata = [],
                    Id = "vedlegg",
                    AllowedContentTypes = new List<string>() { "application/pdf", "image/png", "image/jpeg" },
                    MinCount = 0,
                    TaskIds = ["Task_1"],
                },
                new()
                {
                    Description = [],
                    AllowedContributors = [],
                    AllowedKeysForUserDefinedMetadata = [],
                    Id = "ref-data-as-pdf",
                    AllowedContentTypes = new List<string>() { "application/pdf" },
                    MinCount = 1,
                    TaskIds = ["Task_1"],
                },
            ],
            PartyTypesAllowed = new PartyTypesAllowed()
            {
                BankruptcyEstate = true,
                Organisation = true,
                Person = true,
                SubUnit = true,
            },
            OnEntry = new OnEntry() { Show = "select-instance" },
            Features = enabledFrontendFeatures,
            ExternalApiIds = [],
        };
        var actual = appMetadata.ApplicationMetadata;
        actual.Should().NotBeNull();
        actual.Should().BeEquivalentTo(expected);
    }

    [Fact]
    public async Task GetApplicationMetadata_every_read_returns_a_copy_of_its_own()
    {
        AppFiles appFiles = GetAppFiles("AppMetadata", "default.applicationmetadata.json");
        Mock<IFrontendFeatures> appFeaturesMock = new();
        appFeaturesMock.Setup(af => af.GetDictionary()).Returns(new Dictionary<string, bool>() { { "footer", true } });
        IAppMetadata appMetadata = SetupAppMetadata(appFiles, null, appFeaturesMock.Object);
        ApplicationMetadata expected = new("tdd/bestilling")
        {
            // A list or dictionary the file leaves out is empty in the copy
            Description = [],
            PresentationFields = [],
            DataFields = [],
            Keywords = [],
            ContactPoints = [],
            UnmappedProperties = [],
            Id = "tdd/bestilling",
            Org = "tdd",
            Title = new Dictionary<string, string>() { { "nb", "Bestillingseksempelapp" } },
            DataTypes =
            [
                new()
                {
                    Description = [],
                    AllowedContributors = [],
                    AllowedKeysForUserDefinedMetadata = [],
                    Id = "vedlegg",
                    AllowedContentTypes = ["application/pdf", "image/png", "image/jpeg"],
                    MinCount = 0,
                    TaskIds = ["Task_1"],
                },
                new()
                {
                    Description = [],
                    AllowedContributors = [],
                    AllowedKeysForUserDefinedMetadata = [],
                    Id = "ref-data-as-pdf",
                    AllowedContentTypes = ["application/pdf"],
                    MinCount = 1,
                    TaskIds = ["Task_1"],
                },
            ],
            PartyTypesAllowed = new PartyTypesAllowed()
            {
                BankruptcyEstate = true,
                Organisation = true,
                Person = true,
                SubUnit = true,
            },
            OnEntry = new OnEntry() { Show = "select-instance" },
            Features = new Dictionary<string, bool>() { { "footer", true } },
            ExternalApiIds = [],
        };
        var actual = appMetadata.ApplicationMetadata;
        var actual2 = appMetadata.ApplicationMetadata;
        appFeaturesMock.Verify(af => af.GetDictionary());
        appFeaturesMock.VerifyAll();
        actual.Should().NotBeNull();
        actual.Should().BeEquivalentTo(expected);
        actual2.Should().BeEquivalentTo(expected);
        // One copy per snapshot, shared by every reader
        Assert.Same(actual, actual2);
    }

    [Fact]
    public void GetApplicationMetadata_is_a_new_copy_after_the_snapshot_changes()
    {
        var accessor = new AppFilesAccessor(GetAppFiles("AppMetadata", "default.applicationmetadata.json"));
        IAppMetadata appMetadata = new AppMetadata(accessor);
        var first = appMetadata.ApplicationMetadata;

        accessor.Update(GetAppFiles("AppMetadata", "default.applicationmetadata.json"));

        Assert.NotSame(first, appMetadata.ApplicationMetadata);
        Assert.Same(appMetadata.ApplicationMetadata, appMetadata.ApplicationMetadata);
    }

    [Fact]
    public async Task GetApplicationMetadata_onEntry_InstanceSelection_DefaultSelectedOption_read_legacy_value_if_new_not_set()
    {
        Dictionary<string, bool> enabledFrontendFeatures = [];

        AppFiles appFiles = GetAppFiles("AppMetadata", "onentry-legacy-selectoptions.applicationmetadata.json");
        IAppMetadata appMetadata = SetupAppMetadata(appFiles);
        ApplicationMetadata expected = new("tdd/bestilling")
        {
            // A list or dictionary the file leaves out is empty in the copy
            Description = [],
            PresentationFields = [],
            DataFields = [],
            Keywords = [],
            ContactPoints = [],
            UnmappedProperties = [],
            Id = "tdd/bestilling",
            Org = "tdd",
            Title = new Dictionary<string, string>() { { "nb", "Bestillingseksempelapp" } },
            DataTypes =
            [
                new()
                {
                    Description = [],
                    AllowedContributors = [],
                    AllowedKeysForUserDefinedMetadata = [],
                    Id = "vedlegg",
                    AllowedContentTypes = ["application/pdf", "image/png", "image/jpeg"],
                    MinCount = 0,
                    TaskIds = ["Task_1"],
                },
                new()
                {
                    Description = [],
                    AllowedContributors = [],
                    AllowedKeysForUserDefinedMetadata = [],
                    Id = "ref-data-as-pdf",
                    AllowedContentTypes = ["application/pdf"],
                    MinCount = 1,
                    TaskIds = ["Task_1"],
                },
            ],
            PartyTypesAllowed = new PartyTypesAllowed()
            {
                BankruptcyEstate = true,
                Organisation = true,
                Person = true,
                SubUnit = true,
            },
            OnEntry = new OnEntry()
            {
                Show = "select-instance",
                InstanceSelection = new()
                {
                    SortDirection = "desc",
                    RowsPerPageOptions = [5, 3, 10, 25, 50, 100],
                    DefaultRowsPerPage = 1,
                    DefaultSelectedOption = 1,
                },
            },
            Features = enabledFrontendFeatures,
            ExternalApiIds = [],
        };
        var actual = appMetadata.ApplicationMetadata;
        actual.Should().NotBeNull();
        actual.Should().BeEquivalentTo(expected);
        actual.OnEntry?.InstanceSelection?.DefaultSelectedOption.Should().Be(1);
    }

    [Fact]
    public async Task GetApplicationMetadata_onEntry_supports_new_option()
    {
        Dictionary<string, bool> enabledFrontendFeatures = [];

        AppFiles appFiles = GetAppFiles("AppMetadata", "onentry-new-selectoptions.applicationmetadata.json");
        IAppMetadata appMetadata = SetupAppMetadata(appFiles);
        ApplicationMetadata expected = new ApplicationMetadata("tdd/bestilling")
        {
            // A list or dictionary the file leaves out is empty in the copy
            Description = [],
            PresentationFields = [],
            DataFields = [],
            Keywords = [],
            ContactPoints = [],
            UnmappedProperties = [],
            Id = "tdd/bestilling",
            Org = "tdd",
            Title = new Dictionary<string, string>() { { "nb", "Bestillingseksempelapp" } },
            DataTypes =
            [
                new()
                {
                    Description = [],
                    AllowedContributors = [],
                    AllowedKeysForUserDefinedMetadata = [],
                    Id = "vedlegg",
                    AllowedContentTypes = ["application/pdf", "image/png", "image/jpeg"],
                    MinCount = 0,
                    TaskIds = ["Task_1"],
                },
                new()
                {
                    Description = [],
                    AllowedContributors = [],
                    AllowedKeysForUserDefinedMetadata = [],
                    Id = "ref-data-as-pdf",
                    AllowedContentTypes = ["application/pdf"],
                    MinCount = 1,
                    TaskIds = ["Task_1"],
                },
            ],
            PartyTypesAllowed = new PartyTypesAllowed()
            {
                BankruptcyEstate = true,
                Organisation = true,
                Person = true,
                SubUnit = true,
            },
            OnEntry = new OnEntry()
            {
                Show = "select-instance",
                InstanceSelection = new()
                {
                    SortDirection = "desc",
                    RowsPerPageOptions = [5, 3, 10, 25, 50, 100],
                    DefaultSelectedOption = 2,
                },
            },
            Features = enabledFrontendFeatures,
            ExternalApiIds = [],
        };
        var actual = appMetadata.ApplicationMetadata;
        actual.Should().NotBeNull();
        actual.Should().BeEquivalentTo(expected);
        actual.OnEntry?.InstanceSelection?.DefaultSelectedOption.Should().Be(2);
    }

    [Fact]
    public async Task GetApplicationMetadata_onEntry_prefer_new_option()
    {
        Dictionary<string, bool> enabledFrontendFeatures = [];

        AppFiles appFiles = GetAppFiles("AppMetadata", "onentry-prefer-new-selectoptions.applicationmetadata.json");
        IAppMetadata appMetadata = SetupAppMetadata(appFiles);
        ApplicationMetadata expected = new ApplicationMetadata("tdd/bestilling")
        {
            // A list or dictionary the file leaves out is empty in the copy
            Description = [],
            PresentationFields = [],
            DataFields = [],
            Keywords = [],
            ContactPoints = [],
            UnmappedProperties = [],
            Id = "tdd/bestilling",
            Org = "tdd",
            Title = new Dictionary<string, string>() { { "nb", "Bestillingseksempelapp" } },
            DataTypes =
            [
                new()
                {
                    Description = [],
                    AllowedContributors = [],
                    AllowedKeysForUserDefinedMetadata = [],
                    Id = "vedlegg",
                    AllowedContentTypes = ["application/pdf", "image/png", "image/jpeg"],
                    MinCount = 0,
                    TaskIds = ["Task_1"],
                },
                new()
                {
                    Description = [],
                    AllowedContributors = [],
                    AllowedKeysForUserDefinedMetadata = [],
                    Id = "ref-data-as-pdf",
                    AllowedContentTypes = ["application/pdf"],
                    MinCount = 1,
                    TaskIds = ["Task_1"],
                },
            ],
            PartyTypesAllowed = new PartyTypesAllowed()
            {
                BankruptcyEstate = true,
                Organisation = true,
                Person = true,
                SubUnit = true,
            },
            OnEntry = new OnEntry()
            {
                Show = "select-instance",
                InstanceSelection = new()
                {
                    SortDirection = "desc",
                    RowsPerPageOptions = [5, 3, 10, 25, 50, 100],
                    DefaultRowsPerPage = 1,
                    DefaultSelectedOption = 3,
                },
            },
            Features = enabledFrontendFeatures,
            ExternalApiIds = [],
        };
        var actual = appMetadata.ApplicationMetadata;
        actual.Should().NotBeNull();
        actual.Should().BeEquivalentTo(expected);
        actual.OnEntry?.InstanceSelection?.DefaultSelectedOption.Should().Be(3);
    }

    [Fact]
    public async Task GetApplicationMetadata_logo_can_instantiate_with_source_and_DisplayAppOwnerNameInHeader()
    {
        Dictionary<string, bool> enabledFrontendFeatures = [];

        AppFiles appFiles = GetAppFiles("AppMetadata", "logo-org-source.applicationmetadata.json");
        IAppMetadata appMetadata = SetupAppMetadata(appFiles);
        ApplicationMetadata expected = new("tdd/bestilling")
        {
            // A list or dictionary the file leaves out is empty in the copy
            Description = [],
            PresentationFields = [],
            DataFields = [],
            Keywords = [],
            ContactPoints = [],
            UnmappedProperties = [],
            Id = "tdd/bestilling",
            Org = "tdd",
            Title = new Dictionary<string, string>() { { "nb", "Bestillingseksempelapp" } },
            DataTypes =
            [
                new()
                {
                    Description = [],
                    AllowedContributors = [],
                    AllowedKeysForUserDefinedMetadata = [],
                    Id = "vedlegg",
                    AllowedContentTypes = ["application/pdf", "image/png", "image/jpeg"],
                    MinCount = 0,
                    TaskIds = ["Task_1"],
                },
                new()
                {
                    Description = [],
                    AllowedContributors = [],
                    AllowedKeysForUserDefinedMetadata = [],
                    Id = "ref-data-as-pdf",
                    AllowedContentTypes = ["application/pdf"],
                    MinCount = 1,
                    TaskIds = ["Task_1"],
                },
            ],
            PartyTypesAllowed = new PartyTypesAllowed()
            {
                BankruptcyEstate = true,
                Organisation = true,
                Person = true,
                SubUnit = true,
            },
            OnEntry = new OnEntry()
            {
                Show = "select-instance",
                InstanceSelection = new()
                {
                    SortDirection = "desc",
                    RowsPerPageOptions = [5, 3, 10, 25, 50, 100],
                    DefaultRowsPerPage = 1,
                    DefaultSelectedOption = 3,
                },
            },
            Logo = new Logo
            {
                Source = "org",
                DisplayAppOwnerNameInHeader = true,
                Size = "medium",
            },
            Features = enabledFrontendFeatures,
            ExternalApiIds = [],
        };
        var actual = appMetadata.ApplicationMetadata;
        actual.Should().NotBeNull();
        actual.Should().BeEquivalentTo(expected);
    }

    [Fact]
    public async Task GetApplicationMetadata_should_include_registered_externalApiIds()
    {
        string[] externalApiIds = ["api1", "api2"];
        AppFiles appFiles = GetAppFiles("AppMetadata", "default.applicationmetadata.json");
        var externalApiFactoryMock = new Mock<IExternalApiFactory>();
        externalApiFactoryMock.Setup(f => f.GetAllExternalApiIds()).Returns(externalApiIds);

        IAppMetadata appMetadata = SetupAppMetadata(appFiles, externalApiFactoryMock.Object);

        var actual = appMetadata.ApplicationMetadata;
        actual.ExternalApiIds.Should().BeEquivalentTo(externalApiIds);
    }

    [Fact]
    public void The_immutable_copy_has_the_same_runtime_values()
    {
        AppFiles appFiles = GetAppFiles("AppMetadata", "default.applicationmetadata.json");
        var frontendFeatures = new Mock<IFrontendFeatures>();
        frontendFeatures
            .Setup(f => f.GetDictionary())
            .Returns(new Dictionary<string, bool> { ["jsonObjectInDataResponse"] = true });
        var accessor = new AppFilesAccessor(
            appFiles,
            new AppRuntimeValues(frontendFeatures.Object.GetDictionary(), ["api1", "api2"])
        );
        IAppMetadata appMetadata = new AppMetadata(accessor);

        var immutable = accessor.Parsed.ApplicationMetadata;
        var legacy = appMetadata.ApplicationMetadata;

        Assert.True(immutable.Features["jsonObjectInDataResponse"]);
        Assert.Equal<string>(["api1", "api2"], immutable.ExternalApiIds);
        Assert.Equal(legacy.OnEntry?.Show, immutable.OnEntry?.Show);
        Assert.NotNull(immutable.OnEntry?.Show);
        Assert.Equal(
            JsonSerializer.Serialize(legacy, _jsonSerializerOptions),
            JsonSerializer.Serialize(immutable.ToLegacy(), _jsonSerializerOptions)
        );
    }

    [Fact]
    public async Task GetApplicationMetadata_deserializes_unmapped_properties()
    {
        AppFiles appFiles = GetAppFiles("AppMetadata", "unmapped-properties.applicationmetadata.json");
        IAppMetadata appMetadata = SetupAppMetadata(appFiles);
        var actual = appMetadata.ApplicationMetadata;
        actual.Should().NotBeNull();
        actual.UnmappedProperties.Should().NotBeNull();
        actual.UnmappedProperties!["foo"].Should().BeOfType<JsonElement>();
        ((JsonElement)actual.UnmappedProperties["foo"]).GetProperty("bar").GetString().Should().Be("baz");
    }

    [Fact]
    public async Task GetApplicationMetadata_deserialize_serialize_unmapped_properties()
    {
        AppFiles appFiles = GetAppFiles("AppMetadata", "unmapped-properties.applicationmetadata.json");
        IAppMetadata appMetadata = SetupAppMetadata(appFiles);
        var appMetadataObj = appMetadata.ApplicationMetadata;
        string serialized = JsonSerializer.Serialize(appMetadataObj, _jsonSerializerOptions);
        serialized = serialized.Replace(
            Altinn.App.Core.Internal.LibraryVersion.File ?? throw new Exception("Couldn't get library version"),
            "--AltinnNugetVersion--"
        );

        await Verify(serialized);
    }

    [Fact]
    public void GetApplicationMetadata_throws_ApplicationConfigException_if_file_not_found()
    {
        // The app files are loaded, and refused, before IAppMetadata can read them
        Assert.Throws<ApplicationConfigException>(() =>
            SetupAppMetadata(GetAppFiles("AppMetadata", "notfound.applicationmetadata.json"))
        );
    }

    [Fact]
    public void GetApplicationMetadata_throw_ApplicationConfigException_if_deserialization_fails()
    {
        // The app files are loaded, and refused, before IAppMetadata can read them
        Assert.Throws<ApplicationConfigException>(() =>
            SetupAppMetadata(GetAppFiles("AppMetadata", "invalid.applicationmetadata.json"))
        );
    }

    [Fact]
    public void GetApplicationMetadata_throws_ApplicationConfigException_if_deserialization_fails_due_to_string_in_int()
    {
        AppFiles appFiles = GetAppFiles("AppMetadata", "invalid-int.applicationmetadata.json");
        // The app files are parsed, and refused, before IAppMetadata can read them
        Assert.Throws<ApplicationConfigException>(() => SetupAppMetadata(appFiles));
    }

    [Fact]
    public async Task GetApplicationXACMLPolicy_return_policyfile_as_string()
    {
        AppFiles appFiles = GetAppFiles(subfolder: "AppPolicy", policyFilename: "policy.xml");
        IAppMetadata appMetadata = SetupAppMetadata(appFiles);
        string expected = "<?xml version=\"1.0\" encoding=\"utf-8\"?>" + Environment.NewLine + "<root>policy</root>";
        var actual = appMetadata.XacmlPolicy;
        actual.Should().BeEquivalentTo(expected);
    }

    [Fact]
    public async Task GetApplicationXACMLPolicy_throws_FileNotFoundException_if_file_not_found()
    {
        AppFiles appFiles = GetAppFiles(subfolder: "AppPolicy", policyFilename: "notfound.xml");
        IAppMetadata appMetadata = SetupAppMetadata(appFiles);
        Assert.Throws<FileNotFoundException>(() => appMetadata.XacmlPolicy);
    }

    [Fact]
    public async Task GetApplicationBPMNProcess_return_process_as_string()
    {
        AppFiles appFiles = GetAppFiles(subfolder: "AppProcess", bpmnFilename: "process.bpmn");
        IAppMetadata appMetadata = SetupAppMetadata(appFiles);
        string expected = "<?xml version=\"1.0\" encoding=\"utf-8\"?>" + Environment.NewLine + "<root>process</root>";
        var actual = appMetadata.ProcessDefinition;
        actual.Should().BeEquivalentTo(expected);
    }

    [Fact]
    public async Task GetApplicationBPMNProcess_throws_ApplicationConfigException_if_file_not_found()
    {
        AppFiles appFiles = GetAppFiles(subfolder: "AppProcess", policyFilename: "notfound.xml");
        IAppMetadata appMetadata = SetupAppMetadata(appFiles);
        Assert.Throws<ApplicationConfigException>(() => appMetadata.ProcessDefinition);
    }

    /// <summary>
    /// The app files with the given test data files from a sub folder of TestData, or without the ones not given.
    /// </summary>
    private AppFiles GetAppFiles(
        string subfolder,
        string appMetadataFilename = "",
        string bpmnFilename = "",
        string policyFilename = ""
    )
    {
        // A test that is about other files gets a minimal application metadata, as the loader refuses an app
        // without it
        var app =
            appMetadataFilename.Length == 0
                ? TestApp.Files()
                : TestApp.Files().Without(AppFilesLoader.ApplicationMetadataPath);
        app = With(app, "config/applicationmetadata.json", appMetadataFilename);
        app = With(app, "config/authorization/policy.xml", policyFilename);
        app = With(app, "config/process/process.bpmn", bpmnFilename);
        return app.Load();

        TestApp With(TestApp app, string appPath, string fileName)
        {
            string path = Path.Join(_appBasePath, subfolder, fileName);
            return fileName.Length == 0 || !File.Exists(path) ? app : app.With(appPath, File.ReadAllBytes(path));
        }
    }

    private static IAppMetadata SetupAppMetadata(
        AppFiles files,
        IExternalApiFactory? externalApiFactory = null,
        IFrontendFeatures? frontendFeatures = null
    )
    {
        if (externalApiFactory is null)
        {
            var _externalApiFactoryMock = new Mock<IExternalApiFactory>();
            _externalApiFactoryMock
                .Setup(f => f.GetExternalApiClient(It.IsAny<string>()))
                .Returns((IExternalApiClient?)null);
            _externalApiFactoryMock.Setup(f => f.GetAllExternalApiIds()).Returns([]);
            externalApiFactory = _externalApiFactoryMock.Object;
        }

        // The runtime values the hosted service gives the parsed app files when the app starts
        var features = (frontendFeatures ?? new FrontendFeatures(new ConfigurationBuilder().Build())).GetDictionary();
        var appFiles = new AppFilesAccessor(
            files,
            new AppRuntimeValues(features, [.. externalApiFactory.GetAllExternalApiIds()])
        );
        return new AppMetadata(appFiles);
    }

    [Fact]
    public void GetApplicationMetadata_copyInstanceSettings_deserializes_settings()
    {
        AppFiles appFiles = GetAppFiles("AppMetadata", "copy-instance-settings.applicationmetadata.json");
        IAppMetadata appMetadata = SetupAppMetadata(appFiles);
        CopyInstanceSettings expectedCopyInstanceSettings = new()
        {
            Enabled = true,
            ExcludedDataTypes = ["vedlegg"],
            ExcludedDataFields = ["group1.felt2"],
            IncludeAttachments = true,
            IncludeDueBefore = true,
            IncludedDataValues = ["appVersion", "customerId"],
            IncludedPresentationTexts = ["name"],
        };

        var actual = appMetadata.ApplicationMetadata;

        actual.Should().NotBeNull();
        actual.CopyInstanceSettings.Should().BeEquivalentTo(expectedCopyInstanceSettings);
    }

    [Fact]
    public void GetApplicationMetadata_onProcessEnd_deserializes_confirm()
    {
        AppFiles appFiles = GetAppFiles("AppMetadata", "on-process-end.applicationmetadata.json");
        IAppMetadata appMetadata = SetupAppMetadata(appFiles);

        Assert.True(appMetadata.ApplicationMetadata.OnProcessEnd?.Confirm);
    }
}
