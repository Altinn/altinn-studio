using System.Text.Json;
using System.Text.Json.Serialization;
using Altinn.App.Core.Configuration;
using Altinn.App.Core.Features;
using Altinn.App.Core.Features.Validation.Default;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Internal.Data;
using Altinn.App.Core.Internal.Texts;
using Altinn.App.Core.Models;
using Altinn.App.Core.Models.Layout;
using Altinn.App.Core.Models.Validation;
using Altinn.App.Core.Tests.LayoutExpressions.TestUtilities;
using Altinn.App.Core.Tests.TestUtils;
using Altinn.Platform.Storage.Interface.Models;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using Xunit.Abstractions;

namespace Altinn.App.Core.Tests.Features.Validators.Default;

public class ExpressionValidatorTests
{
    private readonly ITestOutputHelper _output;
    private readonly ExpressionValidator _validator;
    private readonly Mock<ILogger<ExpressionValidator>> _logger = new();
    private readonly Mock<IAppResources> _appResources = new(MockBehavior.Strict);
    private readonly Mock<IAppMetadata> _appMetadata = new(MockBehavior.Strict);
    private readonly IOptions<FrontEndSettings> _frontendSettings = Microsoft.Extensions.Options.Options.Create(
        new FrontEndSettings()
    );
    private static readonly JsonSerializerOptions _jsonSerializerOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public ExpressionValidatorTests(ITestOutputHelper output)
    {
        var accessCheckerMock = new Mock<IDataElementAccessChecker>();
        accessCheckerMock.Setup(x => x.CanRead(It.IsAny<Instance>(), It.IsAny<DataType>())).ReturnsAsync(true);

        var serviceProviderMock = new Mock<IServiceProvider>();
        serviceProviderMock
            .Setup(x => x.GetService(typeof(IDataElementAccessChecker)))
            .Returns(accessCheckerMock.Object);

        _output = output;
        _validator = new ExpressionValidator(
            _logger.Object,
            _appResources.Object,
            _appMetadata.Object,
            serviceProviderMock.Object
        );
    }

    public async Task<ExpressionValidationTestModel> LoadData(string fileName, string folder)
    {
        var data = await File.ReadAllTextAsync(Path.Join(folder, fileName));
        _output.WriteLine(data);
        return JsonSerializer.Deserialize<ExpressionValidationTestModel>(data, _jsonSerializerOptions)!;
    }

    [Theory]
    [FileNamesInFolderData("Features/Validators/expression-validation-tests/backend")]
    public async Task RunExpressionValidationTestsForBackend(string fileName, string folder)
    {
        await RunExpressionValidationTest(fileName, folder);
    }

    [Theory]
    [CommonExpressionValidationTestFiles]
    public async Task RunExpressionValidationTestsForShared(string fileName, string folder)
    {
        await RunExpressionValidationTest(fileName, folder);
    }

    private async Task RunExpressionValidationTest(string fileName, string folder)
    {
        var testCase = await LoadData(fileName, folder);

        var instance = new Instance() { Id = "1337/fa0678ad-960d-4307-aba2-ba29c9804c9d", AppId = "org/app" };
        var dataElement = new DataElement { DataType = "default" };
        var dataType = new DataType() { Id = "default" };
        var appMedatada = new ApplicationMetadata("org/app") { DataTypes = [dataType] };

        var layout = new UiFolderComponent(testCase.Layouts, "layout", dataType);
        var componentModel = new LayoutModel([layout], null);
        var translationService = new TranslationService(
            new AppIdentifier("org", "app"),
            _appResources.Object,
            new AppFilesAccessor(new AppFiles()),
            FakeLoggerXunit.Get<TranslationService>(_output)
        );

        var dataModel = DynamicClassBuilder.DataObjectFromJsonDocument(testCase.FormData);

        var dataAccessor = new InstanceDataAccessorFake(
            instance,
            appMedatada,
            translationService,
            componentModel,
            new FrontEndSettings(),
            null,
            null
        )
        {
            { dataElement, dataModel },
        };
        var evaluatorState = dataAccessor.GetLayoutEvaluatorState();
        Assert.NotNull(evaluatorState);

        _appResources
            .Setup(ar => ar.GetTexts("org", "app", "nb"))
            .ReturnsAsync(
                testCase.TextResources is null
                    ? null
                    : new TextResource { Language = "nb", Resources = testCase.TextResources }
            );

        // The validator runs on the data without hidden data, as ValidationService runs it, which then moves the
        // fields of its issues to the rows the user sees
        var cleanAccessor = dataAccessor.GetCleanAccessor();
        var validationIssues = await _validator.ValidateFormData(
            dataElement,
            cleanAccessor,
            JsonSerializer.Serialize(testCase.ValidationConfig)
        );

        var result = new List<object>();
        foreach (var issue in validationIssues)
        {
            result.Add(
                new
                {
                    Message = issue.CustomTextKey,
                    Severity = issue.Severity,
                    Field = issue.Field is null ? null : await cleanAccessor.ToOriginalField(dataElement, issue.Field),
                }
            );
        }

        var expected = testCase.Expects.Select(e => new
        {
            Message = e.Message,
            Severity = e.Severity,
            Field = e.Field,
        });

        result.Should().BeEquivalentTo(expected);
    }

    [Fact]
    public async Task ValidateFormData_TaskWithoutLayouts_ValidatesAllFields()
    {
        var instance = new Instance() { Id = "1337/fa0678ad-960d-4307-aba2-ba29c9804c9d", AppId = "org/app" };
        var dataElement = new DataElement { DataType = "default" };
        var dataType = new DataType() { Id = "default" };
        var appMedatada = new ApplicationMetadata("org/app") { DataTypes = [dataType] };
        var translationService = new TranslationService(
            new AppIdentifier("org", "app"),
            _appResources.Object,
            new AppFilesAccessor(new AppFiles()),
            FakeLoggerXunit.Get<TranslationService>(_output)
        );
        var dataModel = DynamicClassBuilder.DataObjectFromJsonDocument(
            JsonDocument.Parse("""{ "form": { "name": "none" } }""").RootElement
        );

        var dataAccessor = new InstanceDataAccessorFake(
            instance,
            appMedatada,
            translationService,
            layout: null,
            new FrontEndSettings(),
            null,
            null
        )
        {
            { dataElement, dataModel },
        };

        var validationIssues = await _validator.ValidateFormData(
            dataElement,
            dataAccessor,
            """
            {
              "validations": { "form.name": ["none-is-not-allowed"] },
              "definitions": {
                "none-is-not-allowed": {
                  "message": "none is not allowed",
                  "severity": "error",
                  "condition": ["equals", ["dataModel", ["argv", 0]], "none"]
                }
              }
            }
            """
        );

        var issue = Assert.Single(validationIssues);
        Assert.Equal("form.name", issue.Field);
        Assert.Equal("none is not allowed", issue.CustomTextKey);
    }
}

public class CommonExpressionValidationTestFilesAttribute()
    : FileNamesInFolderDataAttribute(TestAttributeHelper.CommonExpressionTestsPath("validation")) { }

public record ExpressionValidationTestModel
{
    [JsonPropertyName("name")]
    public required string Name { get; set; }

    [JsonPropertyName("expects")]
    public required ExpectedObject[] Expects { get; set; }

    [JsonPropertyName("validationConfig")]
    public required JsonElement ValidationConfig { get; set; }

    [JsonPropertyName("formData")]
    public required JsonElement FormData { get; set; }

    [JsonPropertyName("layouts")]
    public required IReadOnlyDictionary<string, JsonElement> Layouts { get; set; }

    [JsonPropertyName("textResources")]
    public List<TextResourceElement>? TextResources { get; set; }

    public class ExpectedObject
    {
        [JsonPropertyName("message")]
        public required string Message { get; set; }

        [JsonPropertyName("severity")]
        [JsonConverter(typeof(FrontendSeverityConverter))]
        public required ValidationIssueSeverity Severity { get; set; }

        [JsonPropertyName("field")]
        public required string Field { get; set; }
    }
}
