using System.Collections.Immutable;
using System.Text.Json.Serialization;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Internal.Texts;
using Altinn.App.Core.Models.Expressions;
using Altinn.App.Core.Models.Layout;
using Altinn.App.Core.Models.Layout.Components;
using Altinn.App.Tests.Common.Fixtures;
using Altinn.Platform.Storage.Interface.Models;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Xunit.Abstractions;

namespace Altinn.App.Core.Tests.Internal.Texts;

public class TranslationServiceInstanceTests
{
    private readonly ITestOutputHelper _output;

    public TranslationServiceInstanceTests(ITestOutputHelper output)
    {
        _output = output;
    }

    public class SkjemaModel
    {
        public string? Input1 { get; set; }
    }

    public class ApplicantModel
    {
        [JsonPropertyName("name")]
        public string? Name { get; set; }
    }

    [Fact]
    public async Task TranslateTextKey_WithDataSources()
    {
        var fixture = new MockedServiceCollection();
        fixture.OutputHelper = _output;
        var language = "esperanto";
        fixture.AddTextResource(
            language,
            new TextResourceElement()
            {
                Id = "resourceKey",
                Value = "AppName: {0}, Value: {1}",
                Variables =
                [
                    new TextResourceVariable() { DataSource = "text", Key = "appName" },
                    new TextResourceVariable() { DataSource = "dataModel.default", Key = "Input1" },
                ],
            }
        );

        await using var provider = fixture.BuildServiceProvider();
        var dataAccessor = await provider.CreateInstanceDataMutatorWithDataAndLayout(
            new SkjemaModel() { Input1 = "123Test" },
            [
                new UnknownComponent
                {
                    Id = "input1",
                    PageId = "page1",
                    LayoutId = "layoutSet1",
                    Type = "Input",
                    Hidden = default,
                    RemoveWhenHidden = default,
                    Required = default,
                    ReadOnly = default,
                    DataModelBindings = new Dictionary<string, ModelBinding>()
                    {
                        {
                            "simpleBinding",
                            new ModelBinding { Field = nameof(SkjemaModel.Input1) }
                        },
                    },
                    TextResourceBindings = ImmutableDictionary<string, Expression>.Empty,
                },
            ],
            language
        );
        var translationService = provider.GetRequiredService<ITranslationService>();

        var translation = await translationService.TranslateTextKey("resourceKey", dataAccessor);

        Assert.Equal("AppName: Testapplikasjon, Value: 123Test", translation);
    }

    [Theory]
    [InlineData("Søknad", "Tjeneste", "Title", "Tittel", "Søknad")]
    [InlineData("", "Tjeneste", "Title", "Tittel", "Tjeneste")]
    [InlineData(" ", null, "Title", "Tittel", "Title")]
    [InlineData(null, "", "Title", "Tittel", "Title")]
    [InlineData(null, null, "", "Tittel", "Tittel")]
    [InlineData(null, null, null, "Tittel", "Tittel")]
    [InlineData(null, null, null, "", MockedServiceCollection.App)]
    public async Task AppName_IsTheFirstNameThatIsNotBlank(
        string? appName,
        string? serviceName,
        string? title,
        string bokmålTitle,
        string expected
    )
    {
        var fixture = new MockedServiceCollection();
        AddText("appName", appName);
        AddText("ServiceName", serviceName);
        fixture.AppMetadata.Title = new Dictionary<string, string> { ["nb"] = bokmålTitle };
        if (title is not null)
        {
            fixture.AppMetadata.Title.Add("en", title);
        }

        await using var provider = fixture.BuildServiceProvider();

        Assert.Equal(
            expected,
            await provider.GetRequiredService<ITranslationService>().TranslateTextKey("appName", "en")
        );

        void AddText(string id, string? value)
        {
            if (value is not null)
            {
                fixture.AddTextResource("en", new TextResourceElement { Id = id, Value = value });
            }
        }
    }

    [Fact]
    public async Task AppName_ThatIsBlankAndPartOfServiceName_HasItsKeyThere()
    {
        var fixture = new MockedServiceCollection();
        fixture.AddTextResource("nb", new TextResourceElement { Id = "appName", Value = "" });
        fixture.AddTextResource(
            "nb",
            new TextResourceElement
            {
                Id = "ServiceName",
                Value = "Tjeneste ({0})",
                Variables = [new TextResourceVariable { DataSource = "text", Key = "appName" }],
            }
        );
        await using var provider = fixture.BuildServiceProvider();

        Assert.Equal(
            "Tjeneste (appName)",
            await provider.GetRequiredService<ITranslationService>().TranslateTextKey("appName", "nb")
        );
    }

    [Theory]
    [InlineData("Kari", "Kari")]
    [InlineData("", "Tittel")]
    public async Task AppName_IsNotTheAnswerInItsVariable_WhenThatIsBlank(string answer, string expected)
    {
        var fixture = new MockedServiceCollection();
        fixture.AddTextResource(
            "nb",
            new TextResourceElement
            {
                Id = "appName",
                Value = "{0}",
                Variables = [new TextResourceVariable { DataSource = "dataModel.applicantmodel", Key = "name" }],
            }
        );
        fixture.AppMetadata.Title = new Dictionary<string, string> { ["nb"] = "Tittel" };
        DataType dataType = fixture.AddDataType<ApplicantModel>();
        await using var provider = fixture.BuildServiceProvider();
        var data = await provider.CreateInstanceDataUnitOfWork(new ApplicantModel { Name = answer }, dataType, "nb");

        Assert.Equal(
            expected,
            await provider.GetRequiredService<ITranslationService>().TranslateTextKey("appName", data)
        );
    }

    [Fact]
    public async Task TranslateTextKey_WithDataModelDefault_WithoutLayoutSet_ThrowsException()
    {
        var fixture = new MockedServiceCollection();
        fixture.OutputHelper = _output;
        var language = "nb";

        // Set up a text resource that uses dataModel.default
        fixture.AddTextResource(
            language,
            new TextResourceElement()
            {
                Id = "testResource",
                Value = "Value: {0}",
                Variables = [new TextResourceVariable() { DataSource = "dataModel.default", Key = "Input1" }],
            }
        );

        // Add a data type but NO layout set
        var dataType = fixture.AddDataType<SkjemaModel>();

        await using var provider = fixture.BuildServiceProvider();

        // Override the mock to return null instead of throwing for GetLayoutModelForFolder
        // Must be done after BuildServiceProvider() since TryAddCommonServices sets up the default mock
        fixture
            .Mock<IAppResources>()
            .Setup(a => a.GetLayoutModelForFolder(It.IsAny<string>()))
            .Returns(null as LayoutModel);

        var dataAccessor = await provider.CreateInstanceDataUnitOfWork(
            new SkjemaModel() { Input1 = "test value" },
            dataType,
            language
        );

        var translationService = provider.GetRequiredService<ITranslationService>();

        // Should throw because dataModel.default requires a layout-set to resolve the default data type
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            translationService.TranslateTextKey("testResource", dataAccessor)
        );
        Assert.Contains("dataModel.default", exception.Message);
        Assert.Contains("no layout-set is available", exception.Message);
    }

    [Fact]
    public async Task TranslateTextKey_WithExplicitDataType_WithoutLayoutSet_ReturnsValue()
    {
        var fixture = new MockedServiceCollection();
        fixture.OutputHelper = _output;
        var language = "nb";

        var dataType = fixture.AddDataType<SkjemaModel>(dataTypeId: "SkjemaModel");

        // Set up a text resource that uses an explicit data type (not "default")
        fixture.AddTextResource(
            language,
            new TextResourceElement()
            {
                Id = "testResource",
                Value = "Value: {0}",
                Variables = [new TextResourceVariable() { DataSource = "dataModel.SkjemaModel", Key = "Input1" }],
            }
        );

        await using var provider = fixture.BuildServiceProvider();

        // Override the mock to return null instead of throwing for GetLayoutModelForFolder
        // Must be done after BuildServiceProvider() since TryAddCommonServices sets up the default mock
        fixture
            .Mock<IAppResources>()
            .Setup(a => a.GetLayoutModelForFolder(It.IsAny<string>()))
            .Returns(null as LayoutModel);

        var dataAccessor = await provider.CreateInstanceDataUnitOfWork(
            new SkjemaModel() { Input1 = "explicit type value" },
            dataType,
            language
        );

        var translationService = provider.GetRequiredService<ITranslationService>();

        // Should succeed because we're using an explicit data type name, not "default"
        var translation = await translationService.TranslateTextKey("testResource", dataAccessor);

        Assert.Equal("Value: explicit type value", translation);
    }
}
