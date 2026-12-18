using System.Security.Claims;
using System.Text.Json;
using Altinn.App.Api.Controllers;
using Altinn.App.Core.Configuration;
using Altinn.App.Core.Features;
using Altinn.App.Core.Features.Auth;
using Altinn.App.Core.Features.Process;
using Altinn.App.Core.Helpers.Serialization;
using Altinn.App.Core.Infrastructure.Clients.Pdf;
using Altinn.App.Core.Internal.AppModel;
using Altinn.App.Core.Internal.Auth;
using Altinn.App.Core.Internal.Data;
using Altinn.App.Core.Internal.Expressions;
using Altinn.App.Core.Internal.Instances;
using Altinn.App.Core.Internal.Pdf;
using Altinn.App.Core.Internal.Process;
using Altinn.App.Core.Internal.Process.Elements;
using Altinn.App.Core.Internal.Process.Elements.AltinnExtensionProperties;
using Altinn.App.Core.Internal.Process.ProcessTasks.ServiceTasks;
using Altinn.App.Core.Internal.Texts;
using Altinn.App.Core.Models;
using Altinn.App.Core.Models.Expressions;
using Altinn.Platform.Profile.Models;
using Altinn.Platform.Storage.Interface.Models;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using Moq.Protected;
using IAppMetadata = Altinn.App.Core.Internal.App.IAppMetadata;
using IAppResources = Altinn.App.Core.Internal.App.IAppResources;

namespace Altinn.App.Api.Tests.Controllers;

public class PdfControllerTests
{
    private readonly string _org = "org";
    private readonly string _app = "app";
    private readonly Guid _instanceId = new("e11e3e0b-a45c-48fb-a968-8d4ddf868c80");
    private readonly int _partyId = 12345;
    private string _taskId = "Task_1";
    private string _instanceAppId = "org/app";
    private const string ModelDataElementId = "7b5a1f0e-6d8c-4a3b-9e2f-1c4d5e6f7a8b";
    private const string SubformDataElementId = "3c9e2d1f-8a7b-4c6d-9e5f-0a1b2c3d4e5f";

    private readonly Mock<IAppResources> _appResources = new();
    private readonly IOptionsMonitor<PlatformSettings> _platformSettingsOptions =
        new TestOptionsMonitor<PlatformSettings>(TestRuntimeConfiguration.PlatformSettings());
    private readonly Mock<IInstanceClient> _instanceClient = new();
    private readonly Mock<IAppModel> _appModel = new();
    private readonly Mock<IProcessReader> _processReader = new();
    private readonly Mock<IAppMetadata> _appMetadata = new();
    private readonly Mock<IDataElementAccessChecker> _dataElementAccessChecker = new();
    private readonly Mock<IDataClientWithStorageMetadata> _dataClientWithStorageMetadata;
    private readonly Mock<IInstanceMutationClient> _mutationClient;

    private readonly IOptions<PdfGeneratorSettings> _pdfGeneratorSettingsOptions = Options.Create<PdfGeneratorSettings>(
        new() { }
    );

    private readonly Mock<IAuthenticationContext> _authenticationContext = new();

    private readonly Mock<ILogger<PdfService>> _logger = new();
    private readonly Mock<ITranslationService> _translationService = new();

    private Instance _instance =>
        new()
        {
            Org = _org,
            AppId = _instanceAppId,
            Id = $"{_partyId}/{_instanceId}",
            Process = new ProcessState() { CurrentTask = new ProcessElementInfo() { ElementId = _taskId } },
            Data =
            [
                new DataElement() { Id = ModelDataElementId, DataType = "model" },
                new DataElement() { Id = SubformDataElementId, DataType = "subform-model" },
            ],
        };

    public PdfControllerTests()
    {
        _dataClientWithStorageMetadata = new Mock<IDataClientWithStorageMetadata>();
        _mutationClient = new Mock<IInstanceMutationClient>();
        _instanceClient
            .Setup(a =>
                a.GetInstance(
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<int>(),
                    It.IsAny<Guid>(),
                    It.IsAny<StorageAuthenticationMethod?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(() => _instance);
        SetupDataTypes("ref-data-as-pdf");

        _authenticationContext.Setup(s => s.Current).Returns(TestAuthentication.GetUserAuthentication());
    }

    private PdfService NewPdfService(
        PdfGeneratorClient pdfGeneratorClient,
        IOptions<GeneralSettings> generalSettingsOptions
    )
    {
        var pdfService = new PdfService(
            pdfGeneratorClient,
            _pdfGeneratorSettingsOptions,
            generalSettingsOptions,
            _logger.Object,
            _translationService.Object,
            _appResources.Object,
            new InstanceDataUnitOfWorkInitializer(
                _dataClientWithStorageMetadata.Object,
                _mutationClient.Object,
                _appMetadata.Object,
                _translationService.Object,
                new ModelSerializationService(_appModel.Object),
                _appResources.Object,
                Options.Create(new FrontEndSettings())
            )
        );
        return pdfService;
    }

    private PdfController NewPdfController(IPdfService pdfService)
    {
        return new PdfController(
            _instanceClient.Object,
            pdfService,
            _processReader.Object,
            _authenticationContext.Object,
            _appResources.Object,
            _appMetadata.Object,
            _dataElementAccessChecker.Object
        );
    }

    [Fact]
    public async Task Request_In_Dev_Should_Generate()
    {
        IOptions<GeneralSettings> generalSettingsOptions = Options.Create(
            TestRuntimeConfiguration.Fill(new GeneralSettings { HostName = "local.altinn.cloud" })
        );

        var handler = new Mock<HttpMessageHandler>();
        var httpClient = new HttpClient(handler.Object);

        var logger = new Mock<ILogger<PdfGeneratorClient>>();
        var authenticationTokenResolver = BuildAuthenticationTokenResolver();

        var pdfGeneratorClient = new PdfGeneratorClient(
            logger.Object,
            httpClient,
            _pdfGeneratorSettingsOptions,
            _platformSettingsOptions,
            authenticationTokenResolver.Object
        );
        var pdfService = NewPdfService(pdfGeneratorClient, generalSettingsOptions);
        var pdfController = NewPdfController(pdfService);

        string? requestBody = null;
        using (
            var mockResponse = new HttpResponseMessage()
            {
                StatusCode = System.Net.HttpStatusCode.OK,
                Content = new StringContent("PDF"),
            }
        )
        {
            handler
                .Protected()
                .Setup<Task<HttpResponseMessage>>(
                    "SendAsync",
                    ItExpr.IsAny<HttpRequestMessage>(),
                    ItExpr.IsAny<CancellationToken>()
                )
                .Returns<HttpRequestMessage, CancellationToken>(
                    async (m, c) =>
                    {
                        requestBody = await m.Content!.ReadAsStringAsync();
                        return mockResponse;
                    }
                );

            var result = await pdfController.GetPdfPreview(_org, _app, _partyId, _instanceId);
            result.Should().BeOfType(typeof(FileContentResult));
        }

        requestBody
            .Should()
            .Contain(
                @"url"":""http://local.altinn.cloud/org/app/instance/12345/e11e3e0b-a45c-48fb-a968-8d4ddf868c80/Task_1?pdf=1"
            );
    }

    [Fact]
    public async Task Request_In_TT02_Should_Generate()
    {
        IOptions<GeneralSettings> generalSettingsOptions = Options.Create(
            TestRuntimeConfiguration.Fill(new GeneralSettings { HostName = "org.apps.tt02.altinn.no" })
        );

        var handler = new Mock<HttpMessageHandler>();
        var httpClient = new HttpClient(handler.Object);

        var logger = new Mock<ILogger<PdfGeneratorClient>>();
        var authenticationTokenResolver = BuildAuthenticationTokenResolver();

        var pdfGeneratorClient = new PdfGeneratorClient(
            logger.Object,
            httpClient,
            _pdfGeneratorSettingsOptions,
            _platformSettingsOptions,
            authenticationTokenResolver.Object
        );
        var pdfService = NewPdfService(pdfGeneratorClient, generalSettingsOptions);
        var pdfController = NewPdfController(pdfService);

        string? requestBody = null;
        using (
            var mockResponse = new HttpResponseMessage()
            {
                StatusCode = System.Net.HttpStatusCode.OK,
                Content = new StringContent("PDF"),
            }
        )
        {
            handler
                .Protected()
                .Setup<Task<HttpResponseMessage>>(
                    "SendAsync",
                    ItExpr.IsAny<HttpRequestMessage>(),
                    ItExpr.IsAny<CancellationToken>()
                )
                .Returns<HttpRequestMessage, CancellationToken>(
                    async (m, c) =>
                    {
                        requestBody = await m.Content!.ReadAsStringAsync();
                        return mockResponse;
                    }
                );

            var result = await pdfController.GetPdfPreview(_org, _app, _partyId, _instanceId);
            result.Should().BeOfType(typeof(FileContentResult));
        }

        requestBody
            .Should()
            .Contain(
                @"url"":""http://org.apps.tt02.altinn.no/org/app/instance/12345/e11e3e0b-a45c-48fb-a968-8d4ddf868c80/Task_1?pdf=1"
            );
    }

    [Fact]
    public async Task Request_For_Pdf_Service_Task_Should_Generate_That_Task()
    {
        _processReader
            .Setup(x => x.GetFlowElement("Task_Pdf"))
            .Returns(
                new ServiceTask
                {
                    Id = "Task_Pdf",
                    ExtensionElements = new()
                    {
                        TaskExtension = new()
                        {
                            TaskType = "pdf",
                            PdfConfiguration = new() { AutoPdfTaskIds = ["Task_1", "Task_2"] },
                        },
                    },
                }
            );

        (ActionResult result, string? requestBody) = await GetPdfPreview(taskId: "Task_Pdf");

        result.Should().BeOfType<FileContentResult>();
        requestBody
            .Should()
            .Contain(
                @"url"":""http://local.altinn.cloud/org/app/instance/12345/e11e3e0b-a45c-48fb-a968-8d4ddf868c80/Task_Pdf?pdf=1"
            )
            .And.Contain("task=Task_1")
            .And.Contain("task=Task_2");
    }

    [Fact]
    public async Task Request_For_Subform_Pdf_Service_Task_Should_Generate_That_Subform()
    {
        SetupSubformPdfTask();

        (ActionResult result, string? requestBody) = await GetPdfPreview(
            taskId: "Task_SubformPdf",
            dataElementId: new Guid(SubformDataElementId)
        );

        // The entry renders from the subform's UI folder; the subform PDF task needs no UI folder of its own
        result.Should().BeOfType<FileContentResult>();
        RenderedUrl(requestBody)
            .Should()
            .Be(
                "http://local.altinn.cloud/org/app/instance/12345/e11e3e0b-a45c-48fb-a968-8d4ddf868c80/Task_SubformPdf"
                    + $"?pdf=1&lang=nb&subformUiFolder=Subform&subformDataElementId={SubformDataElementId}"
            );
    }

    [Fact]
    public async Task Request_For_Subform_Pdf_Service_Task_Should_Only_Render_The_Subform()
    {
        // Like the service task, a subform PDF task renders its subform, even if the task has a PDF configuration too
        SetupSubformPdfTask(autoPdfTaskIds: ["Task_1"]);

        (ActionResult result, string? requestBody) = await GetPdfPreview(
            taskId: "Task_SubformPdf",
            dataElementId: new Guid(SubformDataElementId)
        );

        result.Should().BeOfType<FileContentResult>();
        RenderedUrl(requestBody)
            .Should()
            .EndWith(
                $"/Task_SubformPdf?pdf=1&lang=nb&subformUiFolder=Subform&subformDataElementId={SubformDataElementId}"
            );
    }

    [Theory]
    [InlineData(null)]
    [InlineData(ModelDataElementId)]
    [InlineData("00000000-0000-0000-0000-000000000001")]
    public async Task Request_For_Subform_Pdf_Service_Task_Without_A_Subform_Should_Return_BadRequest(
        string? dataElementId
    )
    {
        SetupSubformPdfTask();

        (ActionResult result, string? requestBody) = await GetPdfPreview(
            taskId: "Task_SubformPdf",
            dataElementId: dataElementId is null ? null : new Guid(dataElementId)
        );

        result.Should().BeOfType<BadRequestObjectResult>();
        requestBody.Should().BeNull();
    }

    [Theory]
    [InlineData(null)]
    [InlineData(SubformDataElementId)]
    public async Task Preview_Of_An_Instance_At_A_Subform_Pdf_Service_Task_Previews_That_Task(string? dataElementId)
    {
        // The task renders one entry at a time, so a preview without an entry says so rather than timing out
        SetupSubformPdfTask();
        _taskId = "Task_SubformPdf";

        (ActionResult result, string? requestBody) = await GetPdfPreview(
            taskId: null,
            dataElementId: dataElementId is null ? null : new Guid(dataElementId)
        );

        if (dataElementId is null)
        {
            result
                .Should()
                .BeOfType<BadRequestObjectResult>()
                .Which.Value.Should()
                .Be("dataElementId must be the id of a data element of type subform-model");
            requestBody.Should().BeNull();
            return;
        }

        result.Should().BeOfType<FileContentResult>();
        RenderedUrl(requestBody)
            .Should()
            .EndWith(
                $"/Task_SubformPdf?pdf=1&lang=nb&subformUiFolder=Subform&subformDataElementId={SubformDataElementId}"
            );
    }

    [Fact]
    public async Task Preview_Of_A_Subform_Without_TaskId_Uses_The_Subform_Pdf_Task_Of_Its_Data_Type()
    {
        SetupSubformPdfTask();

        (ActionResult result, string? requestBody) = await GetPdfPreview(
            taskId: null,
            dataElementId: new Guid(SubformDataElementId)
        );

        result.Should().BeOfType<FileContentResult>();
        RenderedUrl(requestBody)
            .Should()
            .EndWith(
                $"/Task_SubformPdf?pdf=1&lang=nb&subformUiFolder=Subform&subformDataElementId={SubformDataElementId}"
            );
    }

    [Theory]
    [InlineData(ModelDataElementId, "No subform PDF service task renders data elements of type model")]
    [InlineData(
        "00000000-0000-0000-0000-000000000001",
        "dataElementId must be the id of a data element in the instance"
    )]
    public async Task Preview_Of_A_Data_Element_Without_TaskId_And_Without_Its_Subform_Pdf_Task_Is_Rejected(
        string dataElementId,
        string expected
    )
    {
        SetupSubformPdfTask();

        (ActionResult result, string? requestBody) = await GetPdfPreview(
            taskId: null,
            dataElementId: new Guid(dataElementId)
        );

        result.Should().BeOfType<BadRequestObjectResult>().Which.Value.Should().Be(expected);
        requestBody.Should().BeNull();
    }

    [Fact]
    public async Task Preview_Of_A_Subform_Without_TaskId_And_Several_Subform_Pdf_Tasks_Is_Rejected()
    {
        SetupSubformPdfTask();
        _processReader
            .Setup(x => x.GetProcessTasks())
            .Returns([SubformPdfTask("Task_SubformPdf"), SubformPdfTask("Task_OtherSubformPdf")]);

        (ActionResult result, string? requestBody) = await GetPdfPreview(
            taskId: null,
            dataElementId: new Guid(SubformDataElementId)
        );

        result
            .Should()
            .BeOfType<BadRequestObjectResult>()
            .Which.Value.Should()
            .Be(
                "Several subform PDF service tasks render data elements of type subform-model. Add taskId to choose one"
            );
        requestBody.Should().BeNull();
    }

    [Theory]
    [InlineData("en", "lang=en")]
    [InlineData(null, "lang=nn")]
    [InlineData("", "lang=nn")]
    public async Task Preview_Should_Be_In_The_Requested_Language_Or_The_Users(string? language, string expected)
    {
        _authenticationContext
            .Setup(s => s.Current)
            .Returns(
                TestAuthentication.GetUserAuthentication(
                    profileSettingPreference: new ProfileSettingPreference { Language = "nn" }
                )
            );

        (ActionResult result, string? requestBody) = await GetPdfPreview(taskId: null, language: language);

        result.Should().BeOfType<FileContentResult>();
        requestBody.Should().Contain(expected);
    }

    [Fact]
    public async Task Request_For_Unknown_Task_Should_Return_NotFound()
    {
        (ActionResult result, string? requestBody) = await GetPdfPreview(taskId: "Task_Unknown");

        result.Should().BeOfType<NotFoundObjectResult>();
        requestBody.Should().BeNull();
    }

    [Fact]
    public async Task Request_For_Non_Pdf_Task_Should_Return_BadRequest()
    {
        _processReader
            .Setup(x => x.GetFlowElement("Task_Data"))
            .Returns(
                new ProcessTask
                {
                    Id = "Task_Data",
                    ExtensionElements = new() { TaskExtension = new() { TaskType = "data" } },
                }
            );

        (ActionResult result, string? requestBody) = await GetPdfPreview(taskId: "Task_Data");

        result.Should().BeOfType<BadRequestObjectResult>();
        requestBody.Should().BeNull();
    }

    /// <summary>The UI folder of the PDF service task in a test.</summary>
    public enum PdfTaskFolder
    {
        /// <summary>The task has no UI folder.</summary>
        None,

        /// <summary>The folder lists a waiting page and names no pdfLayoutName.</summary>
        WithoutPdfLayoutName,

        /// <summary>The folder lists a waiting page and names a pdfLayoutName.</summary>
        WithPdfLayoutName,
    }

    /// <summary>The tasks the PDF service task lists in autoPdfTaskIds in a test.</summary>
    public enum AutoPdfTasks
    {
        /// <summary>No tasks listed.</summary>
        None,

        /// <summary>Task_1 and Task_2 listed.</summary>
        Task1AndTask2,
    }

    /// <summary>Which task the preview in a test is asked for.</summary>
    public enum PreviewedTask
    {
        /// <summary>The request names the PDF task, while the instance is at another task.</summary>
        NamedPdfTask,

        /// <summary>The request names no task, and the instance is at the PDF task.</summary>
        CurrentPdfTask,
    }

    /// <summary>
    /// The setups a PDF service task can render, each previewed both ways. A task with neither a pdfLayoutName nor
    /// autoPdfTaskIds stops the app from starting (see PdfServiceTask.ValidateConfiguration), so no instance reaches
    /// it and no preview is asked of it.
    /// </summary>
    public static TheoryData<PdfTaskFolder, AutoPdfTasks, PreviewedTask> PdfServiceTaskSetups() =>
        new()
        {
            // The automatic PDF of the listed tasks, without a UI folder
            { PdfTaskFolder.None, AutoPdfTasks.Task1AndTask2, PreviewedTask.NamedPdfTask },
            { PdfTaskFolder.None, AutoPdfTasks.Task1AndTask2, PreviewedTask.CurrentPdfTask },
            // The automatic PDF of the listed tasks, from a folder whose only page is a waiting page
            { PdfTaskFolder.WithoutPdfLayoutName, AutoPdfTasks.Task1AndTask2, PreviewedTask.NamedPdfTask },
            { PdfTaskFolder.WithoutPdfLayoutName, AutoPdfTasks.Task1AndTask2, PreviewedTask.CurrentPdfTask },
            // The pdfLayoutName layout
            { PdfTaskFolder.WithPdfLayoutName, AutoPdfTasks.None, PreviewedTask.NamedPdfTask },
            { PdfTaskFolder.WithPdfLayoutName, AutoPdfTasks.None, PreviewedTask.CurrentPdfTask },
            // The pdfLayoutName layout, with listed tasks passed along as well
            { PdfTaskFolder.WithPdfLayoutName, AutoPdfTasks.Task1AndTask2, PreviewedTask.NamedPdfTask },
            { PdfTaskFolder.WithPdfLayoutName, AutoPdfTasks.Task1AndTask2, PreviewedTask.CurrentPdfTask },
        };

    [Theory]
    [MemberData(nameof(PdfServiceTaskSetups))]
    public async Task Preview_Of_Pdf_Service_Task_Matches_The_Service_Task(
        PdfTaskFolder folder,
        AutoPdfTasks autoPdfTasks,
        PreviewedTask previewedTask
    )
    {
        // The preview renders what the service task renders
        List<string> autoPdfTaskIds = autoPdfTasks == AutoPdfTasks.Task1AndTask2 ? ["Task_1", "Task_2"] : [];
        var taskExtension = new AltinnTaskExtension
        {
            TaskType = "pdf",
            PdfConfiguration = new() { AutoPdfTaskIds = autoPdfTaskIds },
        };
        _processReader
            .Setup(x => x.GetFlowElement("Task_Pdf"))
            .Returns(
                new ServiceTask
                {
                    Id = "Task_Pdf",
                    ExtensionElements = new() { TaskExtension = taskExtension },
                }
            );
        _processReader.Setup(x => x.GetAltinnTaskExtension("Task_Pdf")).Returns(taskExtension);
        _appResources
            .Setup(x => x.GetLayoutSettingsForFolder("Task_Pdf"))
            .Returns(
                folder switch
                {
                    PdfTaskFolder.None => null,
                    PdfTaskFolder.WithoutPdfLayoutName => new LayoutSettings
                    {
                        Pages = new Pages { Order = ["WaitingPage"] },
                    },
                    _ => new LayoutSettings
                    {
                        Pages = new Pages { Order = ["WaitingPage"], PdfLayoutName = "PdfLayout" },
                    },
                }
            );
        _appResources
            .Setup(x => x.GetLayoutsInFolder("Task_Pdf"))
            .Returns(
                folder == PdfTaskFolder.WithPdfLayoutName
                    ? """{ "WaitingPage": {}, "PdfLayout": {} }"""
                    : """{ "WaitingPage": {} }"""
            );
        if (previewedTask == PreviewedTask.CurrentPdfTask)
        {
            _taskId = "Task_Pdf";
        }

        (ServiceTaskResult taskResult, List<List<string>?> renderedTasks) = await ExecutePdfServiceTask("Task_Pdf");
        (ActionResult result, string? requestBody) = await GetPdfPreview(
            taskId: previewedTask == PreviewedTask.CurrentPdfTask ? null : "Task_Pdf"
        );

        Assert.IsType<CompletedServiceTaskResult>(taskResult);
        Assert.IsType<FileContentResult>(result);
        Assert.NotNull(requestBody);
        Assert.Contains("/Task_Pdf?pdf=1", requestBody);
        List<string> expectedTaskParams = (Assert.Single(renderedTasks) ?? []).Select(id => $"task={id}").ToList();
        Assert.Equal(autoPdfTaskIds.Select(id => $"task={id}"), expectedTaskParams);
        Assert.Equal(
            expectedTaskParams,
            System.Text.RegularExpressions.Regex.Matches(requestBody, @"task=\w+").Select(m => m.Value)
        );
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Task_Pdf")]
    public async Task Preview_Of_An_Instance_Of_Another_App_Is_Not_Found(string? taskId)
    {
        SetupPdfTask();
        SetupDataTypes("ref-data-as-pdf");
        _dataElementAccessChecker.Setup(x => x.CanRead(It.IsAny<Instance>(), It.IsAny<DataType>())).ReturnsAsync(true);
        _instanceAppId = $"{_org}/other-app";

        (ActionResult result, string? requestBody) = await GetPdfPreview(taskId);

        Assert.IsType<NotFoundObjectResult>(result);
        Assert.Null(requestBody);
    }

    /// <summary>Whether the user in a test may read the PDFs that PDF service tasks store.</summary>
    public enum StoredPdfs
    {
        /// <summary>The user may read them.</summary>
        Readable,

        /// <summary>The user lacks the action that reading them requires.</summary>
        NotReadable,

        /// <summary>The app has no data type for them.</summary>
        NoDataType,

        /// <summary>The user may read a data type whose id differs from theirs only in case, but not them.</summary>
        OnlyAnotherCaseReadable,
    }

    [Theory]
    [InlineData("Task_Pdf", StoredPdfs.Readable, true)]
    [InlineData("Task_Pdf", StoredPdfs.NotReadable, false)]
    [InlineData("Task_Pdf", StoredPdfs.NoDataType, false)]
    [InlineData("Task_Pdf", StoredPdfs.OnlyAnotherCaseReadable, false)]
    [InlineData("Task_SubformPdf", StoredPdfs.Readable, true)]
    [InlineData("Task_SubformPdf", StoredPdfs.NotReadable, false)]
    [InlineData("Task_SubformPdf", StoredPdfs.NoDataType, false)]
    // A preview of the form the user is in, which no service task stores
    [InlineData(null, StoredPdfs.Readable, false)]
    public async Task Preview_Is_Rendered_As_The_Service_Owner_Only_When_The_User_May_Read_The_Stored_Pdf(
        string? taskId,
        StoredPdfs storedPdfs,
        bool asServiceOwner
    )
    {
        SetupSubformPdfTask();
        SetupPdfTask();
        SetupDataTypes(
            storedPdfs switch
            {
                StoredPdfs.NoDataType => ["model"],
                StoredPdfs.OnlyAnotherCaseReadable => ["Ref-Data-As-Pdf", "ref-data-as-pdf"],
                _ => ["ref-data-as-pdf"],
            }
        );
        // The app's own access checker, so the test covers the action the data type requires
        var authorizationService = new Mock<IAuthorizationService>();
        authorizationService
            .Setup(x =>
                x.AuthorizeAction(
                    It.IsAny<AppIdentifier>(),
                    It.IsAny<InstanceIdentifier>(),
                    It.IsAny<ClaimsPrincipal>(),
                    It.IsAny<string>(),
                    It.IsAny<string?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(
                (
                    AppIdentifier _,
                    InstanceIdentifier _,
                    ClaimsPrincipal _,
                    string action,
                    string? _,
                    CancellationToken _
                ) =>
                    action == "read-ref-data-as-pdf"
                        ? storedPdfs == StoredPdfs.Readable
                        : storedPdfs == StoredPdfs.OnlyAnotherCaseReadable
            );
        var accessChecker = new DataElementAccessChecker(
            authorizationService.Object,
            new HttpContextAccessor { HttpContext = new DefaultHttpContext() },
            _authenticationContext.Object,
            _appMetadata.Object
        );
        _dataElementAccessChecker
            .Setup(x => x.CanRead(It.IsAny<Instance>(), It.IsAny<DataType>()))
            .Returns<Instance, DataType>(accessChecker.CanRead);
        List<AuthenticationMethod> renderedAs = [];

        (ActionResult result, _) = await GetPdfPreview(
            taskId,
            taskId == "Task_SubformPdf" ? new Guid(SubformDataElementId) : null,
            renderedAs: renderedAs
        );

        Assert.IsType<FileContentResult>(result);
        Assert.Equal(asServiceOwner, Assert.Single(renderedAs) is AuthenticationMethod.AltinnToken);
    }

    private void SetupPdfTask() =>
        _processReader
            .Setup(x => x.GetFlowElement("Task_Pdf"))
            .Returns(
                new ServiceTask
                {
                    Id = "Task_Pdf",
                    ExtensionElements = new()
                    {
                        TaskExtension = new()
                        {
                            TaskType = "pdf",
                            PdfConfiguration = new() { AutoPdfTaskIds = ["Task_1"] },
                        },
                    },
                }
            );

    private void SetupDataTypes(params string[] ids) =>
        _appMetadata
            .Setup(a => a.ApplicationMetadata)
            .Returns(
                new ApplicationMetadata($"{_org}/{_app}")
                {
                    DataTypes = ids.Select(id => new DataType { Id = id, ActionRequiredToRead = $"read-{id}" })
                        .ToList(),
                }
            );

    private async Task<(ServiceTaskResult Result, List<List<string>?> RenderedTasks)> ExecutePdfServiceTask(
        string pdfTaskId
    )
    {
        List<List<string>?> rendered = [];
        var pdfService = new Mock<IPdfService>();
        pdfService
            .Setup(x =>
                x.GeneratePdf(
                    It.IsAny<Instance>(),
                    pdfTaskId,
                    It.IsAny<string>(),
                    It.IsAny<List<string>?>(),
                    It.IsAny<bool>(),
                    It.IsAny<StorageAuthenticationMethod?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback<Instance, string, string, List<string>?, bool, StorageAuthenticationMethod?, CancellationToken>(
                (_, _, _, taskIds, _, _, _) => rendered.Add(taskIds)
            )
            .ReturnsAsync([1, 2, 3]);
        var instance = _instance;
        instance.Process.CurrentTask.ElementId = pdfTaskId;
        var dataMutator = new Mock<IInstanceDataMutator>();
        dataMutator.Setup(x => x.Instance).Returns(instance);
        var translationService = new Mock<ITranslationService>();
        translationService
            .Setup(x =>
                x.TranslateTextKey(
                    It.IsAny<string>(),
                    It.IsAny<IInstanceDataAccessor>(),
                    It.IsAny<ComponentContext?>(),
                    It.IsAny<Dictionary<string, string>?>()
                )
            )
            .ReturnsAsync("receipt.pdf");
        var serviceTask = new PdfServiceTask(
            pdfService.Object,
            translationService.Object,
            _processReader.Object,
            _appResources.Object,
            new Mock<ILogger<PdfServiceTask>>().Object
        );

        ServiceTaskResult result = await serviceTask.Execute(
            new StageContext
            {
                InstanceDataMutator = dataMutator.Object,
                WorkflowId = Guid.NewGuid(),
                StepId = Guid.NewGuid(),
            }
        );
        return (result, rendered);
    }

    private void SetupSubformPdfTask(List<string>? autoPdfTaskIds = null, string? subformDataType = "subform-model")
    {
        _appResources
            .Setup(x => x.GetLayoutSettingsForFolder("Subform"))
            .Returns(new LayoutSettings { DefaultDataType = subformDataType });
        ServiceTask task = SubformPdfTask("Task_SubformPdf", autoPdfTaskIds);
        _processReader.Setup(x => x.GetFlowElement("Task_SubformPdf")).Returns(task);
        _processReader.Setup(x => x.GetProcessTasks()).Returns([task]);
    }

    private static ServiceTask SubformPdfTask(string id, List<string>? autoPdfTaskIds = null) =>
        new()
        {
            Id = id,
            ExtensionElements = new()
            {
                TaskExtension = new()
                {
                    TaskType = "subformPdf",
                    PdfConfiguration = autoPdfTaskIds is null ? null : new() { AutoPdfTaskIds = autoPdfTaskIds },
                    SubformPdfConfiguration = new() { SubformUiFolder = "Subform" },
                },
            },
        };

    private async Task<(ActionResult Result, string? RequestBody)> GetPdfPreview(
        string? taskId,
        Guid? dataElementId = null,
        string? language = null,
        List<AuthenticationMethod>? renderedAs = null
    )
    {
        IOptions<GeneralSettings> generalSettingsOptions = Options.Create(
            TestRuntimeConfiguration.Fill(new GeneralSettings { HostName = "local.altinn.cloud" })
        );

        var handler = new Mock<HttpMessageHandler>();
        var pdfGeneratorClient = new PdfGeneratorClient(
            new Mock<ILogger<PdfGeneratorClient>>().Object,
            new HttpClient(handler.Object),
            _pdfGeneratorSettingsOptions,
            _platformSettingsOptions,
            BuildAuthenticationTokenResolver(renderedAs).Object
        );
        var pdfController = NewPdfController(NewPdfService(pdfGeneratorClient, generalSettingsOptions));

        string? requestBody = null;
        using var mockResponse = new HttpResponseMessage()
        {
            StatusCode = System.Net.HttpStatusCode.OK,
            Content = new StringContent("PDF"),
        };
        handler
            .Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>()
            )
            .Returns<HttpRequestMessage, CancellationToken>(
                async (m, c) =>
                {
                    requestBody = await m.Content!.ReadAsStringAsync();
                    return mockResponse;
                }
            );

        ActionResult result = await pdfController.GetPdfPreview(
            _org,
            _app,
            _partyId,
            _instanceId,
            taskId,
            dataElementId,
            language
        );
        return (result, requestBody);
    }

    /// <summary>
    /// The URL the PDF generator was asked to render.
    /// </summary>
    private static string? RenderedUrl(string? requestBody) =>
        requestBody is null ? null : JsonDocument.Parse(requestBody).RootElement.GetProperty("url").GetString();

    private static Mock<IAuthenticationTokenResolver> BuildAuthenticationTokenResolver(
        List<AuthenticationMethod>? requestedMethods = null
    )
    {
        var authenticationTokenResolver = new Mock<IAuthenticationTokenResolver>();
        authenticationTokenResolver
            .Setup(a => a.GetAccessToken(It.IsAny<AuthenticationMethod>(), It.IsAny<CancellationToken>()))
            .Callback<AuthenticationMethod, CancellationToken>((method, _) => requestedMethods?.Add(method))
            .ReturnsAsync(JwtToken.Parse(TestAuthentication.GetUserToken()));
        return authenticationTokenResolver;
    }
}
