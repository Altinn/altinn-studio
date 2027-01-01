using System.Text.Json;
using Altinn.App.Core.Configuration;
using Altinn.App.Core.Features;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Internal.Expressions;
using Altinn.App.Core.Internal.Texts;
using Altinn.App.Core.Models.Expressions;
using Altinn.App.Core.Models.Layout;
using Altinn.App.Core.Models.Layout.Components;
using Altinn.App.Core.Tests.Internal.Pdf.Content;
using Altinn.App.Core.Tests.LayoutExpressions.TestUtilities;
using Altinn.App.Core.Tests.TestUtils;
using Altinn.Platform.Storage.Interface.Models;
using FluentAssertions;
using Moq;
using Xunit.Abstractions;

namespace Altinn.App.Core.Tests.LayoutExpressions.CommonTests;

public class TestFunctions
{
    private static readonly string[] _functionFoldersNotYetImplemented = ["value"];

    private static readonly string[] _frontendOnlyFunctionFolders = ["_experimentalSelectAndMap"];

    private readonly ITestOutputHelper _output;

    private static readonly JsonSerializerOptions _jsonSerializerOptions = new()
    {
        ReadCommentHandling = JsonCommentHandling.Skip,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public TestFunctions(ITestOutputHelper output)
    {
        _output = output;
    }

    [Theory]
    [SharedTest("argv")]
    public async Task Argv_Theory(string testName, string folder) => await RunTestCase(testName, folder);

    [Theory]
    [SharedTest("and")]
    public async Task And_Theory(string testName, string folder) => await RunTestCase(testName, folder);

    [Theory]
    [SharedTest("formatDate")]
    public async Task FormatDate_Theory(string testName, string folder) => await RunTestCase(testName, folder);

    [Theory]
    [SharedTest("frontendSettings")]
    public async Task FrontendSettings_Theory(string testName, string folder) => await RunTestCase(testName, folder);

    [Theory]
    [SharedTest("component")]
    public async Task Component_Theory(string testName, string folder) => await RunTestCase(testName, folder);

    [Theory]
    [SharedTest("commaContains")]
    public async Task CommaContains_Theory(string testName, string folder) => await RunTestCase(testName, folder);

    [Theory]
    [SharedTest("concat")]
    public async Task Concat_Theory(string testName, string folder) => await RunTestCase(testName, folder);

    [Theory]
    [SharedTest("language")]
    public async Task Language_Theory(string testName, string folder) => await RunTestCase(testName, folder);

    [Theory]
    [SharedTest("compare-equals")]
    public async Task CompareEquals_Theory(string testName, string folder) => await RunTestCase(testName, folder);

    [Theory]
    [SharedTest("compare-error")]
    public async Task CompareError_Theory(string testName, string folder) => await RunTestCase(testName, folder);

    [Theory]
    [SharedTest("compare-greaterThan")]
    public async Task CompareGreaterThan_Theory(string testName, string folder) => await RunTestCase(testName, folder);

    [Theory]
    [SharedTest("compare-isAfter")]
    public async Task CompareIsAfter_Theory(string testName, string folder) => await RunTestCase(testName, folder);

    [Theory]
    [SharedTest("compare-isAfterEq")]
    public async Task CompareIsAfterEq_Theory(string testName, string folder) => await RunTestCase(testName, folder);

    [Theory]
    [SharedTest("compare-isBefore")]
    public async Task CompareIsBefore_Theory(string testName, string folder) => await RunTestCase(testName, folder);

    [Theory]
    [SharedTest("compare-isBeforeEq")]
    public async Task CompareIsBeforeEq_Theory(string testName, string folder) => await RunTestCase(testName, folder);

    [Theory]
    [SharedTest("compare-isSameDay")]
    public async Task CompareIsSameDay_Theory(string testName, string folder) => await RunTestCase(testName, folder);

    [Theory]
    [SharedTest("contains")]
    public async Task Contains_Theory(string testName, string folder) => await RunTestCase(testName, folder);

    [Theory]
    [SharedTest("dataModel")]
    public async Task DataModel_Theory(string testName, string folder) => await RunTestCase(testName, folder);

    [Theory]
    [SharedTest("dataModelMultiple")]
    public async Task DataModelMultiple_Theory(string testName, string folder) => await RunTestCase(testName, folder);

    [Theory]
    [SharedTest("countDataElements")]
    public async Task CountDataElements_Theory(string testName, string folder) => await RunTestCase(testName, folder);

    [Theory]
    [SharedTest("endsWith")]
    public async Task EndsWith_Theory(string testName, string folder) => await RunTestCase(testName, folder);

    [Theory]
    [SharedTest("equals")]
    public async Task Equals_Theory(string testName, string folder) => await RunTestCase(testName, folder);

    [Theory]
    [SharedTest("greaterThan")]
    public async Task GreaterThan_Theory(string testName, string folder) => await RunTestCase(testName, folder);

    [Theory]
    [SharedTest("greaterThanEq")]
    public async Task GreaterThanEq_Theory(string testName, string folder) => await RunTestCase(testName, folder);

    [Theory]
    [SharedTest("if")]
    public async Task If_Theory(string testName, string folder) => await RunTestCase(testName, folder);

    [Theory]
    [SharedTest("not")]
    public async Task Not_Theory(string testName, string folder) => await RunTestCase(testName, folder);

    [Theory]
    [SharedTest("notContains")]
    public async Task NotContains_Theory(string testName, string folder) => await RunTestCase(testName, folder);

    [Theory]
    [SharedTest("instanceContext")]
    public async Task InstanceContext_Theory(string testName, string folder) => await RunTestCase(testName, folder);

    [Theory]
    [SharedTest("lessThan")]
    public async Task LessThan_Theory(string testName, string folder) => await RunTestCase(testName, folder);

    [Theory]
    [SharedTest("lessThanEq")]
    public async Task LessThanEq_Theory(string testName, string folder) => await RunTestCase(testName, folder);

    [Theory]
    [SharedTest("notEquals")]
    public async Task NotEquals_Theory(string testName, string folder) => await RunTestCase(testName, folder);

    [Theory]
    [SharedTest("or")]
    public async Task Or_Theory(string testName, string folder) => await RunTestCase(testName, folder);

    [Theory]
    [SharedTest("text")]
    public async Task Text_Theory(string testName, string folder) => await RunTestCase(testName, folder);

    [Theory]
    [SharedTest("unknown")]
    public async Task Unknown_Theory(string testName, string folder) => await RunTestCase(testName, folder);

    [Theory]
    [SharedTest("upperCase")]
    public async Task UpperCase_Theory(string testName, string folder) => await RunTestCase(testName, folder);

    [Theory]
    [SharedTest("lowerCase")]
    public async Task LowerCase_Theory(string testName, string folder) => await RunTestCase(testName, folder);

    [Theory]
    [SharedTest("upperCaseFirst")]
    public async Task UpperCaseFirst_Theory(string testName, string folder) => await RunTestCase(testName, folder);

    [Theory]
    [SharedTest("lowerCaseFirst")]
    public async Task LowerCaseFirst_Theory(string testName, string folder) => await RunTestCase(testName, folder);

    [Theory]
    [SharedTest("stringSlice")]
    public async Task StringSlice_Theory(string testName, string folder) => await RunTestCase(testName, folder);

    [Theory]
    [SharedTest("stringReplace")]
    public async Task StringReplace_Theory(string testName, string folder) => await RunTestCase(testName, folder);

    [Theory]
    [SharedTest("stringIndexOf")]
    public async Task StringIndexOf_Theory(string testName, string folder) => await RunTestCase(testName, folder);

    [Theory]
    [SharedTest("startsWith")]
    public async Task StartsWith_Theory(string testName, string folder) => await RunTestCase(testName, folder);

    [Theory]
    [SharedTest("stringLength")]
    public async Task StringLength_Theory(string testName, string folder) => await RunTestCase(testName, folder);

    [Theory]
    [SharedTestCases("plus")]
    public async Task Plus_Theory(string testName, ExpressionTestCaseRoot.TestCaseItem testCaseItem) =>
        await RunTestCase(testName, new ExpressionTestCaseRoot(testCaseItem));

    [Theory]
    [SharedTestCases("minus")]
    public async Task Minus_Theory(string testName, ExpressionTestCaseRoot.TestCaseItem testCaseItem) =>
        await RunTestCase(testName, new ExpressionTestCaseRoot(testCaseItem));

    [Theory]
    [SharedTestCases("multiply")]
    public async Task Multiply_Theory(string testName, ExpressionTestCaseRoot.TestCaseItem testCaseItem) =>
        await RunTestCase(testName, new ExpressionTestCaseRoot(testCaseItem));

    [Theory]
    [SharedTestCases("divide")]
    public async Task Divide_Theory(string testName, ExpressionTestCaseRoot.TestCaseItem testCaseItem) =>
        await RunTestCase(testName, new ExpressionTestCaseRoot(testCaseItem));

    [Theory]
    [SharedTest("round")]
    public async Task Round_Theory(string testName, string folder) => await RunTestCase(testName, folder);

    [Theory]
    [SharedTestCases("list")]
    public async Task List_Theory(string testName, ExpressionTestCaseRoot.TestCaseItem testCaseItem) =>
        await RunTestCase(testName, new ExpressionTestCaseRoot(testCaseItem));

    [Theory]
    [SharedTestCases("object")]
    public async Task Object_Theory(string testName, ExpressionTestCaseRoot.TestCaseItem testCaseItem) =>
        await RunTestCase(testName, new ExpressionTestCaseRoot(testCaseItem));

    [Theory]
    [SharedTest("jmespath")]
    public async Task Jmespath_Theory(string testName, string folder) => await RunTestCase(testName, folder);

    [Theory]
    [SharedTest("sum")]
    public async Task Sum_Theory(string testName, string folder) => await RunTestCase(testName, folder);

    [Theory]
    [SharedTest("average")]
    public async Task Average_Theory(string testName, string folder) => await RunTestCase(testName, folder);

    [Theory]
    [SharedTest("count")]
    public async Task Count_Theory(string testName, string folder) => await RunTestCase(testName, folder);

    [Theory]
    [SharedTest("optionLabel")]
    public async Task OptionLabel_Theory(string testName, string folder) => await RunTestCase(testName, folder);

    [Theory]
    [SharedTest("externalApi")]
    public async Task ExternalApi_Theory(string testName, string folder) => await RunTestCase(testName, folder);

    [Theory]
    [SharedTest("authContext")]
    public async Task AuthContext_Theory(string testName, string folder) => await RunTestCase(testName, folder);

    [Theory]
    [SharedTest("linkToPage")]
    public async Task LinkToPage_Theory(string testName, string folder) => await RunTestCase(testName, folder);

    [Theory]
    [SharedTest("linkToComponent")]
    public async Task LinkToComponent_Theory(string testName, string folder) => await RunTestCase(testName, folder);

    [Theory]
    [SharedTest("displayValue")]
    public async Task DisplayValue_Theory(string testName, string folder) => await RunTestCase(testName, folder);

    private static async Task<ExpressionTestCaseRoot> LoadTestCase(string file, string folder)
    {
        ExpressionTestCaseRoot testCase = new();
        var data = await File.ReadAllTextAsync(Path.Join(folder, file));
        try
        {
            testCase = JsonSerializer.Deserialize<ExpressionTestCaseRoot>(data, _jsonSerializerOptions)!;
            testCase.ExpectsFailure = testCase.ExpectsFailureBackend ?? testCase.ExpectsFailure;
        }
        catch (Exception e)
        {
            using var jsonDocument = JsonDocument.Parse(data);

            testCase.Name = jsonDocument.RootElement.GetProperty("name").GetString();
            testCase.ExpectsFailure = jsonDocument.RootElement.TryGetProperty("expectsFailure", out var expectsFailure)
                ? expectsFailure.GetString()
                : null;
            testCase.ParsingException = e;
        }

        testCase.Filename = Path.GetFileName(file);
        testCase.FullPath = file;
        testCase.Folder = folder;
        testCase.RawJson = data;
        testCase.Instance ??= new Instance();
        return testCase;
    }

    private async Task RunTestCase(string testName, string folder)
    {
        var test = await LoadTestCase(testName, folder);
        await RunTestCase(testName, test);
    }

    private async Task RunTestCase(string testName, ExpressionTestCaseRoot test)
    {
        _output.WriteLine(testName);
        _output.WriteLine($"{test.Folder}{Path.DirectorySeparatorChar}{test.Filename}");
        _output.WriteLine(test.RawJson ?? "");
        _output.WriteLine(test.FullPath ?? "");

        IInstanceDataAccessor dataAccessor;
        List<DataType> dataTypes = new();
        if (test.DataModels is null)
        {
            dataTypes.Add(new DataType { Id = "default" });
        }
        else
        {
            dataTypes.AddRange(
                test.DataModels.Select(d => d.DataElement.DataType)
                    .Distinct()
                    .Select(dt => new DataType()
                    {
                        Id = dt,
                        MaxCount = 1,
                        AppLogic = new() { ClassRef = "not-in-user" },
                    })
            );
        }

        var positionalArguments = test
            .PositionalArguments?.Select(e =>
                e.ValueKind switch
                {
                    JsonValueKind.String => e.GetString(),
                    JsonValueKind.Number => e.GetDouble(),
                    JsonValueKind.True => ExpressionValue.True,
                    JsonValueKind.False => ExpressionValue.False,
                    JsonValueKind.Null => ExpressionValue.Null,
                    _ => throw new NotImplementedException($"JsonElement value kind {e.ValueKind} not implemented"),
                }
            )
            .ToArray();

        LayoutModel? componentModel = null;
        if (test.Layouts is not null)
        {
            var layout = new UiFolderComponent(test.Layouts, "layout", dataTypes[0]);
            componentModel = new LayoutModel([layout], null);
        }
        else if (test.Layouts is null && dataTypes.Count > 0)
        {
            // Create a working dummy layout to avoid null reference exceptions and make dataModel lookups work.
            using var document = JsonDocument.Parse(
                """
                {
                    "$schema": "https://altinncdn.no/toolkits/altinn-app-frontend/4/schemas/json/layout/layout.schema.v1.json",
                    "data": {
                        "layout":[
                            {
                                "id": "myParagraph",
                                "type": "paragraph"
                            }
                        ]
                    }
                }
                """
            );
            var pageId = "FormLayout";
            var layoutId = "layout";

            var layout = new UiFolderComponent(
                [PageComponent.Parse(document.RootElement, pageId, layoutId)],
                layoutId,
                dataTypes[0]
            );
            componentModel = new LayoutModel([layout], null);
        }

        var appResourcesMock = new Mock<IAppResources>(MockBehavior.Strict);

        var language = test.ProfileSettings?.Language ?? "nb";
        appResourcesMock
            .Setup(ar => ar.GetTexts(It.IsAny<string>(), It.IsAny<string>(), language))
            .ReturnsAsync(new TextResource() { Resources = test.TextResources ?? [] });

        var translationService = new TranslationService(
            new Core.Models.AppIdentifier("org", "app"),
            appResourcesMock.Object,
            new AppFilesAccessor(new AppFiles()),
            FakeLoggerXunit.Get<TranslationService>(_output)
        );

        if (test.DataModels is null)
        {
            dataAccessor = DynamicClassBuilder.DataAccessorFromJsonDocument(
                test.Instance,
                translationService,
                componentModel,
                test.FrontEndSettings ?? new FrontEndSettings(),
                test.DataModel ?? JsonDocument.Parse("{}").RootElement,
                test.GatewayAction,
                language
            );
        }
        else
        {
            dataAccessor = DynamicClassBuilder.DataAccessorFromJsonDocument(
                test.Instance,
                translationService,
                componentModel,
                test.FrontEndSettings ?? new FrontEndSettings(),
                test.DataModels,
                test.GatewayAction,
                language
            );
        }

        test.Instance.Process =
            test.Process ?? new ProcessState { CurrentTask = new ProcessElementInfo { ElementId = "Task_1" } };
        test.Instance.Data.AddRange(test.InstanceDataElements);
        ((InstanceDataAccessorFake)dataAccessor).Presentation = new PresentationForTest(
            test,
            dataAccessor.Instance,
            component => PrintedDisplayValue.Get(component, test.Layouts!, language)
        );

        var state = dataAccessor.GetLayoutEvaluatorState();
        Assert.NotNull(state);

        ComponentContext? context = null;
        if (test.Context is not null)
        {
            context = await test.GetContextOrNull(state);
        }
        else if (componentModel is not null)
        {
            context = (await componentModel.GenerateComponentContexts(dataAccessor)).First();
        }

        if (test.ExpectsFailure is not null && test.ParsingException is not null)
        {
            test.ParsingException.Message.Should().Be(test.ExpectsFailure);
            return;
        }

        test.ParsingException.Should().BeNull("Loading of test failed");

        if (test.Expression != null)
        {
            await RunTestCaseItem(
                new ExpressionTestCaseRoot.TestCaseItem()
                {
                    Expects = test.Expects,
                    Expression = (Expression)test.Expression,
                    ExpectsFailure = test.ExpectsFailure,
                },
                dataAccessor,
                context,
                positionalArguments
            );
        }

        if (test.TestCases != null)
        {
            foreach (var testCase in test.TestCases)
            {
                await RunTestCaseItem(testCase, dataAccessor, context, positionalArguments);
            }
        }
    }

    private async Task RunTestCaseItem(
        ExpressionTestCaseRoot.TestCaseItem test,
        IInstanceDataAccessor dataAccessor,
        ComponentContext? context,
        ExpressionValue[]? positionalArguments
    )
    {
        _output.WriteLine(test.Name ?? "");
        if (test.ExpectsFailure is not null)
        {
            _output.WriteLine($"Expecting failure: {test.ExpectsFailure}");
            _output.WriteLine($"Expression: {test.Expression}");
            _output.WriteLine("");
            Func<Task> act = async () =>
            {
                var evaluationResult = await ExpressionEvaluator.EvaluateExpressionToExpressionValue(
                    dataAccessor,
                    test.Expression,
                    context!,
                    positionalArguments
                );
                _output.WriteLine($"Unexpected result: {evaluationResult}");
            };
            var exception = (await act.Should().ThrowAsync<Exception>()).Which;
            string message = exception is ExpressionEvaluatorTypeErrorException { Details: var details }
                ? details
                : exception.Message;
            message.Should().MatchEquivalentOf($"*{test.ExpectsFailure}*");

            return;
        }

        _output.WriteLine($"Expecting success: {test.Expects}");
        _output.WriteLine($"Expression: {test.Expression}");
        _output.WriteLine("");
        var result = await ExpressionEvaluator.EvaluateExpressionToExpressionValue(
            dataAccessor,
            test.Expression,
            context!,
            positionalArguments
        );

        switch (test.Expects.ValueKind)
        {
            case JsonValueKind.String:
                Assert.Equal(test.Expects.GetString(), result.String);
                break;
            case JsonValueKind.True:
                Assert.True(result.Bool);
                break;
            case JsonValueKind.False:
                Assert.False(result.Bool);
                break;
            case JsonValueKind.Null:
                Assert.Equal(JsonValueKind.Null, result.ValueKind);
                break;
            case JsonValueKind.Number:
                Assert.Equal(test.Expects.GetDouble(), result.Number);
                break;
            case JsonValueKind.Undefined:
                Assert.Equal(JsonValueKind.Undefined, result.ValueKind);
                break;
            default:
                // Compare serialized json result for object and array
                Assert.Equal(
                    JsonSerializer.Serialize(test.Expects, _jsonSerializerOptions),
                    JsonSerializer.Serialize(result, _jsonSerializerOptions)
                );
                break;
        }
    }

    [Theory]
    [InlineData(ExpressionFunction.optionLabel, 2)]
    [InlineData(ExpressionFunction.externalApi, 2)]
    [InlineData(ExpressionFunction.authContext, 1)]
    public async Task Functions_for_presentation_are_refused_elsewhere(ExpressionFunction function, int arguments)
    {
        var data = DynamicClassBuilder.DataAccessorFromJsonDocument(
            new Instance(),
            Mock.Of<ITranslationService>(),
            layout: null,
            new FrontEndSettings(),
            JsonDocument.Parse("{}").RootElement,
            gatewayAction: null,
            language: null
        );
        var expression = new Expression(function, [.. Enumerable.Repeat(new Expression("a"), arguments)]);
        var context = new ComponentContext(data, component: null, rowIndices: null, dataElementIdentifier: null);

        // The error that expressions with functions the backend does not have give
        await Assert.ThrowsAsync<ExpressionEvaluatorTypeErrorException>(() =>
            ExpressionEvaluator.EvaluateExpressionToExpressionValue(data, expression, context)
        );
    }

    [Fact]
    public void Ensure_tests_For_All_Folders()
    {
        // This is just a way to ensure that all folders have test methods associcated.
        var jsonTestFolders = Directory
            .GetDirectories(TestAttributeHelper.CommonExpressionTestsPath("evaluation", "functions"))
            .Where(d => Directory.GetFiles(d).Any(file => !FileNamesInFolderDataAttribute.IsDisabledInBackend(file)))
            .Select(d => Path.GetFileName(d))
            .OrderBy(s => s)
            .ToArray();
        var testedOrUnsupportedFolders = this.GetType()
            .GetMethods()
            .Select(m =>
                m.CustomAttributes.FirstOrDefault(ca =>
                        ca.AttributeType == typeof(SharedTestAttribute)
                        || ca.AttributeType == typeof(SharedTestCasesAttribute)
                    )
                    ?.ConstructorArguments.FirstOrDefault()
                    .Value
            )
            .OrderBy(s => s)
            .OfType<string>()
            .Concat(_functionFoldersNotYetImplemented)
            .Concat(_frontendOnlyFunctionFolders)
            .OrderBy(d => d)
            .ToArray();
        testedOrUnsupportedFolders
            .Should()
            .Equal(jsonTestFolders, "shared test folders must either have a backend test method or be unsupported");
    }
}

public class SharedTestAttribute(string folder)
    : FileNamesInFolderDataAttribute(
        TestAttributeHelper.CommonExpressionTestsPath("evaluation", "functions", folder)
    ) { }

// Can be used when you only want to run the tests listed in the testCases array in the json file
public class SharedTestCasesAttribute(string folder)
    : TestCasesAttribute(TestAttributeHelper.CommonExpressionTestsPath("evaluation", "functions", folder)) { }
