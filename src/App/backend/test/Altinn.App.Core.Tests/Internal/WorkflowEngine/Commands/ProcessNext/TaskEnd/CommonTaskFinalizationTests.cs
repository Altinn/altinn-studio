using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Xml.Serialization;
using Altinn.App.Core.Configuration;
using Altinn.App.Core.Features;
using Altinn.App.Core.Features.Signing.Services;
using Altinn.App.Core.Helpers.Serialization;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Internal.AppModel;
using Altinn.App.Core.Internal.Data;
using Altinn.App.Core.Internal.Expressions;
using Altinn.App.Core.Internal.Process;
using Altinn.App.Core.Internal.Process.Elements;
using Altinn.App.Core.Internal.Process.Elements.AltinnExtensionProperties;
using Altinn.App.Core.Internal.Storage;
using Altinn.App.Core.Internal.Texts;
using Altinn.App.Core.Internal.WorkflowEngine.Commands;
using Altinn.App.Core.Internal.WorkflowEngine.Commands.ProcessNext.TaskEnd;
using Altinn.App.Core.Internal.WorkflowEngine.Models;
using Altinn.App.Core.Internal.WorkflowEngine.Models.AppCommand;
using Altinn.App.Core.Models;
using Altinn.App.Core.Models.Layout;
using Altinn.App.Tests.Common.Fixtures;
using Altinn.Platform.Storage.Interface.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Moq;

namespace Altinn.App.Core.Tests.Internal.WorkflowEngine.Commands.ProcessNext.TaskEnd;

public class CommonTaskFinalizationTests
{
    private static (UnitOfWorkCommandContext Context, Mock<IInstanceDataMutator> MutatorMock) CreateContextWithMutator(
        Instance instance,
        List<DataType>? dataTypes = null
    )
    {
        var mutatorMock = new Mock<IInstanceDataMutator>();
        mutatorMock.Setup(x => x.Instance).Returns(instance);
        mutatorMock.Setup(x => x.DataTypes).Returns(dataTypes ?? []);

        var context = new UnitOfWorkCommandContext
        {
            StateCarry = new(),
            AppId = new AppIdentifier("ttd", "test-app"),
            InstanceId = new InstanceIdentifier(1337, Guid.NewGuid()),
            InstanceDataMutator = mutatorMock.Object,
            CancellationToken = CancellationToken.None,
            Actor = new Actor { UserId = 1337 },
            Payload = new AppCallbackPayload
            {
                CommandKey = CommonTaskFinalization.Key,
                State = "{}",
                WorkflowId = Guid.Empty,
                StepId = Guid.NewGuid(),
                ExecutionReferenceTime = new DateTimeOffset(2025, 3, 14, 9, 26, 53, TimeSpan.Zero),
            },
        };
        return (context, mutatorMock);
    }

    private static Instance CreateInstance(string taskId = "Task_1")
    {
        return new Instance
        {
            Org = "ttd",
            AppId = "ttd/test-app",
            InstanceOwner = new InstanceOwner { PartyId = "1337" },
            Process = new ProcessState { CurrentTask = new ProcessElementInfo { ElementId = taskId } },
            Data = [],
        };
    }

    private static CommonTaskFinalization CreateCommand(
        ApplicationMetadata applicationMetadata,
        bool removeHiddenData = false,
        Mock<IDataElementAccessChecker>? accessCheckerMock = null,
        IAppResources? appResources = null,
        IProcessReader? processReader = null,
        ISignDocumentManager? signDocumentManager = null
    )
    {
        var appMetadataMock = new Mock<IAppMetadata>();
        appMetadataMock.Setup(x => x.ApplicationMetadata).Returns(applicationMetadata);

        var appModelMock = new Mock<IAppModel>();
        appResources ??= new Mock<IAppResources>().Object;
        var layoutEvaluatorStateInitializer = new LayoutEvaluatorStateInitializer(
            appResources,
            Mock.Of<ITranslationService>(),
            appMetadataMock.Object,
            Options.Create(new FrontEndSettings())
        );

        var appSettings = TestRuntimeConfiguration.Fill(new AppSettings { RemoveHiddenData = removeHiddenData });
        var appSettingsOptions = Options.Create(appSettings);

        if (accessCheckerMock is null)
        {
            accessCheckerMock = new Mock<IDataElementAccessChecker>();
            accessCheckerMock.Setup(x => x.CanRead(It.IsAny<Instance>(), It.IsAny<DataType>())).ReturnsAsync(true);
        }

        return new CommonTaskFinalization(
            appMetadataMock.Object,
            appModelMock.Object,
            processReader ?? new Mock<IProcessReader>().Object,
            signDocumentManager ?? new Mock<ISignDocumentManager>(MockBehavior.Strict).Object,
            new TaskFormDataCleaner(
                appResources,
                layoutEvaluatorStateInitializer,
                appSettingsOptions,
                accessCheckerMock.Object
            )
        );
    }

    [Fact]
    public async Task Execute_RemovesAltinnRowIdsFromFormData()
    {
        // Arrange
        var instance = CreateInstance("Task_1");
        var dataElement = new DataElement { Id = Guid.NewGuid().ToString(), DataType = "model" };
        instance.Data = [dataElement];

        var formDataWrapperMock = new Mock<IFormDataWrapper>();
        formDataWrapperMock.Setup(x => x.BackingData<object>()).Returns(new object());

        var appMetadata = new ApplicationMetadata("ttd/test-app")
        {
            DataTypes =
            [
                new DataType
                {
                    Id = "model",
                    TaskIds = ["Task_1"],
                    AppLogic = new ApplicationLogic { ClassRef = "App.Models.TestModel" },
                },
            ],
        };

        var command = CreateCommand(appMetadata);
        var (context, mutatorMock) = CreateContextWithMutator(instance, appMetadata.DataTypes);
        mutatorMock.Setup(x => x.GetFormDataWrapper(dataElement)).ReturnsAsync(formDataWrapperMock.Object);

        // Act
        var result = await command.Execute(context);

        // Assert
        Assert.IsType<SuccessfulWorkflowEngineCommandResult>(result);
        formDataWrapperMock.Verify(x => x.RemoveAltinnRowIds(), Times.Once);
    }

    [Fact]
    public async Task Execute_RemoveHiddenData_TaskWithoutLayouts_SkipsHiddenDataRemoval()
    {
        // Arrange: a service task that owns a data type with a model, but has no layouts
        var instance = CreateInstance("Verify");
        var dataElement = new DataElement { Id = Guid.NewGuid().ToString(), DataType = "verificationResult" };
        instance.Data = [dataElement];

        var formDataWrapperMock = new Mock<IFormDataWrapper>();
        formDataWrapperMock.Setup(x => x.BackingData<object>()).Returns(new object());

        var appMetadata = new ApplicationMetadata("ttd/test-app")
        {
            DataTypes =
            [
                new DataType
                {
                    Id = "verificationResult",
                    TaskIds = ["Verify"],
                    AppLogic = new ApplicationLogic { ClassRef = "App.Models.VerificationResult" },
                },
            ],
        };

        var appResourcesMock = new Mock<IAppResources>();
        appResourcesMock.Setup(x => x.GetLayoutSettingsForFolder("Verify")).Returns((LayoutSettings?)null);

        var command = CreateCommand(appMetadata, removeHiddenData: true, appResources: appResourcesMock.Object);
        var (context, mutatorMock) = CreateContextWithMutator(instance, appMetadata.DataTypes);
        mutatorMock.Setup(x => x.GetFormDataWrapper(dataElement)).ReturnsAsync(formDataWrapperMock.Object);

        // Act
        var result = await command.Execute(context);

        // Assert
        Assert.IsType<SuccessfulWorkflowEngineCommandResult>(result);
        formDataWrapperMock.Verify(x => x.RemoveAltinnRowIds(), Times.Once);
        appResourcesMock.Verify(x => x.GetLayoutModelForFolder(It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task Execute_RemoveHiddenData_TaskWithLayouts_EvaluatesLayouts()
    {
        // Arrange
        var instance = CreateInstance("Task_1");
        var dataElement = new DataElement { Id = Guid.NewGuid().ToString(), DataType = "model" };
        instance.Data = [dataElement];

        var formDataWrapperMock = new Mock<IFormDataWrapper>();
        formDataWrapperMock.Setup(x => x.BackingData<object>()).Returns(new object());

        var dataType = new DataType
        {
            Id = "model",
            TaskIds = ["Task_1"],
            AppLogic = new ApplicationLogic { ClassRef = "App.Models.TestModel" },
        };
        var appMetadata = new ApplicationMetadata("ttd/test-app") { DataTypes = [dataType] };

        var appResourcesMock = new Mock<IAppResources>();
        appResourcesMock.Setup(x => x.GetLayoutSettingsForFolder("Task_1")).Returns(new LayoutSettings());
        appResourcesMock
            .Setup(x => x.GetLayoutModelForFolder("Task_1"))
            .Returns(new LayoutModel([new UiFolderComponent([], "Task_1", dataType.Id)], null));

        var command = CreateCommand(appMetadata, removeHiddenData: true, appResources: appResourcesMock.Object);
        var (context, mutatorMock) = CreateContextWithMutator(instance, appMetadata.DataTypes);
        mutatorMock.Setup(x => x.GetFormDataWrapper(dataElement)).ReturnsAsync(formDataWrapperMock.Object);

        // Act
        var result = await command.Execute(context);

        // Assert
        Assert.IsType<SuccessfulWorkflowEngineCommandResult>(result);
        appResourcesMock.Verify(x => x.GetLayoutModelForFolder("Task_1"), Times.Once);
    }

    [Fact]
    public async Task Execute_SkipsInaccessibleDataElements()
    {
        // Arrange
        var instance = CreateInstance("Task_1");
        var dataElement = new DataElement { Id = Guid.NewGuid().ToString(), DataType = "restricted" };
        instance.Data = [dataElement];

        var accessCheckerMock = new Mock<IDataElementAccessChecker>();
        accessCheckerMock.Setup(x => x.CanRead(It.IsAny<Instance>(), It.IsAny<DataType>())).ReturnsAsync(false);

        var appMetadata = new ApplicationMetadata("ttd/test-app")
        {
            DataTypes =
            [
                new DataType
                {
                    Id = "restricted",
                    TaskIds = ["Task_1"],
                    AppLogic = new ApplicationLogic { ClassRef = "App.Models.Restricted" },
                },
            ],
        };

        var command = CreateCommand(appMetadata, accessCheckerMock: accessCheckerMock);
        var (context, mutatorMock) = CreateContextWithMutator(instance, appMetadata.DataTypes);

        // Act
        var result = await command.Execute(context);

        // Assert
        Assert.IsType<SuccessfulWorkflowEngineCommandResult>(result);
        mutatorMock.Verify(x => x.GetFormDataWrapper(It.IsAny<DataElementIdentifier>()), Times.Never);
    }

    [Fact]
    public async Task Execute_SeveralElementsOfOneDataType_ChecksReadAccessOnce()
    {
        // Arrange
        var instance = CreateInstance("Task_1");
        var first = new DataElement { Id = Guid.NewGuid().ToString(), DataType = "model" };
        var second = new DataElement { Id = Guid.NewGuid().ToString(), DataType = "model" };
        instance.Data = [first, second];

        var accessCheckerMock = new Mock<IDataElementAccessChecker>();
        accessCheckerMock.Setup(x => x.CanRead(It.IsAny<Instance>(), It.IsAny<DataType>())).ReturnsAsync(true);

        var appMetadata = new ApplicationMetadata("ttd/test-app")
        {
            DataTypes =
            [
                new DataType
                {
                    Id = "model",
                    TaskIds = ["Task_1"],
                    AppLogic = new ApplicationLogic { ClassRef = "App.Models.TestModel" },
                },
            ],
        };

        var command = CreateCommand(appMetadata, accessCheckerMock: accessCheckerMock);
        var (context, mutatorMock) = CreateContextWithMutator(instance, appMetadata.DataTypes);
        var firstWrapper = new Mock<IFormDataWrapper>();
        var secondWrapper = new Mock<IFormDataWrapper>();
        firstWrapper.Setup(x => x.BackingData<object>()).Returns(new object());
        secondWrapper.Setup(x => x.BackingData<object>()).Returns(new object());
        mutatorMock.Setup(x => x.GetFormDataWrapper(first)).ReturnsAsync(firstWrapper.Object);
        mutatorMock.Setup(x => x.GetFormDataWrapper(second)).ReturnsAsync(secondWrapper.Object);

        // Act
        var result = await command.Execute(context);

        // Assert
        Assert.IsType<SuccessfulWorkflowEngineCommandResult>(result);
        accessCheckerMock.Verify(x => x.CanRead(It.IsAny<Instance>(), It.IsAny<DataType>()), Times.Once);
        firstWrapper.Verify(x => x.RemoveAltinnRowIds(), Times.Once);
        secondWrapper.Verify(x => x.RemoveAltinnRowIds(), Times.Once);
    }

    [Fact]
    public async Task Execute_NoMatchingDataTypes_ReturnsSuccessWithNoSideEffects()
    {
        // Arrange
        var instance = CreateInstance("Task_1");

        var appMetadata = new ApplicationMetadata("ttd/test-app")
        {
            DataTypes =
            [
                new DataType
                {
                    Id = "model",
                    TaskIds = ["Task_2"], // Different task
                    AppLogic = new ApplicationLogic { ClassRef = "App.Models.TestModel" },
                },
            ],
        };

        var command = CreateCommand(appMetadata);
        var (context, mutatorMock) = CreateContextWithMutator(instance, appMetadata.DataTypes);

        // Act
        var result = await command.Execute(context);

        // Assert
        Assert.IsType<SuccessfulWorkflowEngineCommandResult>(result);
        mutatorMock.Verify(x => x.GetFormDataWrapper(It.IsAny<DataElementIdentifier>()), Times.Never);
    }

    [Fact]
    public async Task Execute_DataTypeWithoutClassRef_IsSkipped()
    {
        // Arrange
        var instance = CreateInstance("Task_1");
        instance.Data = [new DataElement { Id = Guid.NewGuid().ToString(), DataType = "attachment" }];

        var appMetadata = new ApplicationMetadata("ttd/test-app")
        {
            DataTypes =
            [
                new DataType
                {
                    Id = "attachment",
                    TaskIds = ["Task_1"],
                    AppLogic = null, // No AppLogic/ClassRef
                },
            ],
        };

        var command = CreateCommand(appMetadata);
        var (context, mutatorMock) = CreateContextWithMutator(instance, appMetadata.DataTypes);

        // Act
        var result = await command.Execute(context);

        // Assert
        Assert.IsType<SuccessfulWorkflowEngineCommandResult>(result);
        mutatorMock.Verify(x => x.GetFormDataWrapper(It.IsAny<DataElementIdentifier>()), Times.Never);
    }

    [Fact]
    public async Task Execute_WhenExceptionThrown_ReturnsFailedResult()
    {
        // Arrange
        var instance = CreateInstance("Task_1");
        var dataElement = new DataElement { Id = Guid.NewGuid().ToString(), DataType = "model" };
        instance.Data = [dataElement];

        var appMetadata = new ApplicationMetadata("ttd/test-app")
        {
            DataTypes =
            [
                new DataType
                {
                    Id = "model",
                    TaskIds = ["Task_1"],
                    AppLogic = new ApplicationLogic { ClassRef = "App.Models.TestModel" },
                },
            ],
        };

        var command = CreateCommand(appMetadata);
        var (context, mutatorMock) = CreateContextWithMutator(instance, appMetadata.DataTypes);
        mutatorMock
            .Setup(x => x.GetFormDataWrapper(dataElement))
            .ThrowsAsync(new InvalidOperationException("Form data not found"));

        // Act
        var result = await command.Execute(context);

        // Assert
        var failed = Assert.IsType<FailedWorkflowEngineCommandResult>(result);
        Assert.Contains("Form data not found", failed.ErrorMessage);
    }

    /// <summary>
    /// A task that signs only an earlier task's form data cleans nothing it has signed, so it reads no sign documents.
    /// </summary>
    [Fact]
    public async Task Execute_TaskSignsAnEarlierTasksFormData_ReadsNoSignDocuments()
    {
        // Arrange
        var instance = CreateInstance("Task_2");
        var dataElement = new DataElement { Id = Guid.NewGuid().ToString(), DataType = "own" };
        instance.Data = [new DataElement { Id = Guid.NewGuid().ToString(), DataType = "earlier" }, dataElement];

        var formDataWrapperMock = new Mock<IFormDataWrapper>();
        formDataWrapperMock.Setup(x => x.BackingData<object>()).Returns(new object());

        var appMetadata = new ApplicationMetadata("ttd/test-app")
        {
            DataTypes =
            [
                new DataType
                {
                    Id = "earlier",
                    TaskIds = ["Task_1"],
                    AppLogic = new ApplicationLogic { ClassRef = "App.Models.Earlier" },
                },
                new DataType
                {
                    Id = "own",
                    TaskIds = ["Task_2"],
                    AppLogic = new ApplicationLogic { ClassRef = "App.Models.Own" },
                },
            ],
        };
        var processReaderMock = new Mock<IProcessReader>();
        processReaderMock
            .Setup(r => r.GetAltinnTaskExtension("Task_2"))
            .Returns(
                new AltinnTaskExtension
                {
                    TaskType = "signing",
                    SignatureConfiguration = new AltinnSignatureConfiguration
                    {
                        DataTypesToSign = ["earlier"],
                        SignatureDataType = "signatures",
                    },
                }
            );

        // The sign document manager is a strict mock, so reading the sign documents fails the command.
        var command = CreateCommand(appMetadata, processReader: processReaderMock.Object);
        var (context, mutatorMock) = CreateContextWithMutator(instance, appMetadata.DataTypes);
        mutatorMock.Setup(x => x.GetFormDataWrapper(dataElement)).ReturnsAsync(formDataWrapperMock.Object);

        // Act
        var result = await command.Execute(context);

        // Assert
        Assert.IsType<SuccessfulWorkflowEngineCommandResult>(result);
        formDataWrapperMock.Verify(x => x.RemoveAltinnRowIds(), Times.Once);
    }

    private static IProcessReader SigningTask(string taskId, List<string> dataTypesToSign)
    {
        var processReaderMock = new Mock<IProcessReader>();
        processReaderMock
            .Setup(r => r.GetAltinnTaskExtension(taskId))
            .Returns(
                new AltinnTaskExtension
                {
                    TaskType = "signing",
                    SignatureConfiguration = new AltinnSignatureConfiguration
                    {
                        DataTypesToSign = dataTypesToSign,
                        SignatureDataType = "signatures",
                    },
                }
            );
        return processReaderMock.Object;
    }

    private static ISignDocumentManager SignDocuments(List<SignDocument> signDocuments)
    {
        var signDocumentManagerMock = new Mock<ISignDocumentManager>();
        signDocumentManagerMock
            .Setup(m =>
                m.GetSignDocuments(
                    It.IsAny<IInstanceDataAccessor>(),
                    It.IsAny<AltinnSignatureConfiguration>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(signDocuments);
        return signDocumentManagerMock.Object;
    }

    /// <summary>
    /// As Storage hashes the data it holds when the user signs.
    /// </summary>
    private static string StorageHash(byte[] data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

    /// <summary>
    /// The task end cleans only the task's own form data, so it reads only the forms among them that a sign covers.
    /// </summary>
    [Fact]
    public async Task Execute_SignAlsoCoversAnEarlierTasksForm_ReadsOnlyTheTasksSignedForm()
    {
        // Arrange
        var instance = CreateInstance("Task_2");
        var earlierElement = new DataElement { Id = Guid.NewGuid().ToString(), DataType = "earlier" };
        var signedElement = new DataElement { Id = Guid.NewGuid().ToString(), DataType = "signed" };
        var unsignedElement = new DataElement { Id = Guid.NewGuid().ToString(), DataType = "unsigned" };
        instance.Data = [earlierElement, signedElement, unsignedElement];
        byte[] signedData = "<signed />"u8.ToArray();

        var appMetadata = new ApplicationMetadata("ttd/test-app")
        {
            DataTypes =
            [
                new DataType
                {
                    Id = "earlier",
                    TaskIds = ["Task_1"],
                    AppLogic = new ApplicationLogic { ClassRef = "App.Models.Earlier" },
                },
                new DataType
                {
                    Id = "signed",
                    TaskIds = ["Task_2"],
                    AppLogic = new ApplicationLogic { ClassRef = "App.Models.Signed" },
                },
                new DataType
                {
                    Id = "unsigned",
                    TaskIds = ["Task_2"],
                    AppLogic = new ApplicationLogic { ClassRef = "App.Models.Unsigned" },
                },
            ],
        };
        var command = CreateCommand(
            appMetadata,
            processReader: SigningTask("Task_2", ["earlier", "signed"]),
            signDocumentManager: SignDocuments([
                new SignDocument
                {
                    DataElementSignatures =
                    [
                        new SignDocument.DataElementSignature
                        {
                            DataElementId = earlierElement.Id,
                            Sha256Hash = "the hash of the earlier task's form",
                        },
                        new SignDocument.DataElementSignature
                        {
                            DataElementId = signedElement.Id,
                            Sha256Hash = StorageHash(signedData),
                        },
                    ],
                },
            ])
        );
        var (context, mutatorMock) = CreateContextWithMutator(instance, appMetadata.DataTypes);
        mutatorMock.Setup(x => x.GetBinaryData(signedElement)).ReturnsAsync(signedData);
        var formDataWrapperMock = new Mock<IFormDataWrapper>();
        formDataWrapperMock.Setup(x => x.BackingData<object>()).Returns(new object());
        mutatorMock.Setup(x => x.GetFormDataWrapper(unsignedElement)).ReturnsAsync(formDataWrapperMock.Object);

        // Act
        var result = await command.Execute(context);

        // Assert
        Assert.IsType<SuccessfulWorkflowEngineCommandResult>(result);
        mutatorMock.Verify(x => x.GetBinaryData(signedElement), Times.Once);
        mutatorMock.Verify(x => x.GetBinaryData(earlierElement), Times.Never);
        mutatorMock.Verify(x => x.GetBinaryData(unsignedElement), Times.Never);
        mutatorMock.Verify(x => x.GetFormDataWrapper(signedElement), Times.Never);
        formDataWrapperMock.Verify(x => x.RemoveAltinnRowIds(), Times.Once);
    }

    /// <summary>
    /// Each signee's sign document holds a hash of the form. The form is read once, and stays as it is when any of the
    /// hashes still matches.
    /// </summary>
    [Fact]
    public async Task Execute_FormCoveredByTwoSignDocuments_IsReadOnce()
    {
        // Arrange
        var instance = CreateInstance("Task_1");
        var dataElement = new DataElement { Id = Guid.NewGuid().ToString(), DataType = "model" };
        instance.Data = [dataElement];
        byte[] data = "<model />"u8.ToArray();

        var appMetadata = new ApplicationMetadata("ttd/test-app")
        {
            DataTypes =
            [
                new DataType
                {
                    Id = "model",
                    TaskIds = ["Task_1"],
                    AppLogic = new ApplicationLogic { ClassRef = "App.Models.TestModel" },
                },
            ],
        };
        var command = CreateCommand(
            appMetadata,
            processReader: SigningTask("Task_1", ["model"]),
            signDocumentManager: SignDocuments([
                new SignDocument
                {
                    DataElementSignatures =
                    [
                        new SignDocument.DataElementSignature
                        {
                            DataElementId = dataElement.Id,
                            Sha256Hash = "the hash of the form as the first signee signed it",
                        },
                    ],
                },
                new SignDocument
                {
                    DataElementSignatures =
                    [
                        new SignDocument.DataElementSignature
                        {
                            DataElementId = dataElement.Id,
                            Sha256Hash = StorageHash(data),
                        },
                    ],
                },
            ])
        );
        var (context, mutatorMock) = CreateContextWithMutator(instance, appMetadata.DataTypes);
        mutatorMock.Setup(x => x.GetBinaryData(dataElement)).ReturnsAsync(data);

        // Act
        var result = await command.Execute(context);

        // Assert
        Assert.IsType<SuccessfulWorkflowEngineCommandResult>(result);
        mutatorMock.Verify(x => x.GetBinaryData(dataElement), Times.Once);
        mutatorMock.Verify(x => x.GetFormDataWrapper(dataElement), Times.Never);
    }

    public class FormModel
    {
        [JsonPropertyName("secret")]
        public string? Secret { get; set; }

        [JsonPropertyName("rows")]
        public List<FormRow>? Rows { get; set; }
    }

    public class FormRow
    {
        [XmlAttribute("altinnRowId")]
        [JsonPropertyName("altinnRowId")]
        public Guid AltinnRowId { get; set; }

        [JsonPropertyName("value")]
        public string? Value { get; set; }
    }

    /// <summary>
    /// Form data that still has the hash its sign document holds stays byte for byte as it was signed. Hidden data is
    /// found across all the task's data models, so the signed element has to be left out of the removal itself, not
    /// only out of the list of elements to clean.
    /// </summary>
    [Fact]
    public async Task Execute_LeavesSignedFormDataUnchanged_AndCleansTheTasksOtherFormData()
    {
        // Arrange
        var services = new MockedServiceCollection();
        services.AppSettings.RemoveHiddenData = true;
        DataType signedType = services.AddDataType<FormModel>("signed");
        DataType unsignedType = services.AddDataType<FormModel>("unsigned");
        services.AddLayoutSet(
            signedType,
            """
            {
                "data": {
                    "layout": [
                        {
                            "id": "signed-secret",
                            "type": "Input",
                            "hidden": true,
                            "dataModelBindings": { "simpleBinding": { "dataType": "signed", "field": "secret" } }
                        },
                        {
                            "id": "unsigned-secret",
                            "type": "Input",
                            "hidden": true,
                            "dataModelBindings": { "simpleBinding": { "dataType": "unsigned", "field": "secret" } }
                        }
                    ]
                }
            }
            """
        );
        services.Mock<IAppResources>().Setup(r => r.GetLayoutSettingsForFolder("Task_1")).Returns(new LayoutSettings());
        services
            .Mock<IDataElementAccessChecker>()
            .Setup(c => c.CanRead(It.IsAny<Instance>(), It.IsAny<DataType>()))
            .ReturnsAsync(true);
        services
            .Mock<IProcessReader>()
            .Setup(r => r.GetAltinnTaskExtension("Task_1"))
            .Returns(
                new AltinnTaskExtension
                {
                    TaskType = "signing",
                    SignatureConfiguration = new AltinnSignatureConfiguration
                    {
                        DataTypesToSign = ["signed"],
                        SignatureDataType = "signatures",
                    },
                }
            );
        services.Services.AddTransient<ILayoutEvaluatorStateInitializer, LayoutEvaluatorStateInitializer>();
        var instanceGuid = Guid.NewGuid();
        DataElement signedElement = new() { Id = Guid.NewGuid().ToString(), DataType = signedType.Id };
        DataElement unsignedElement = new() { Id = Guid.NewGuid().ToString(), DataType = unsignedType.Id };
        Dictionary<DataElement, byte[]> stored = [];
        services
            .Mock<ISignDocumentManager>()
            .Setup(m =>
                m.GetSignDocuments(
                    It.IsAny<IInstanceDataAccessor>(),
                    It.IsAny<AltinnSignatureConfiguration>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(() =>
                new List<SignDocument>
                {
                    new()
                    {
                        DataElementSignatures =
                        [
                            new SignDocument.DataElementSignature
                            {
                                DataElementId = signedElement.Id,
                                // As Storage hashes the data it holds when the user signs
                                Sha256Hash = Convert
                                    .ToHexString(SHA256.HashData(stored[signedElement]))
                                    .ToLowerInvariant(),
                            },
                        ],
                    },
                }
            );

        services.Services.AddTransient<TaskFormDataCleaner>();
        await using var provider = services.BuildServiceProvider();

        var serializer = provider.GetRequiredService<ModelSerializationService>();
        var instance = new Instance
        {
            Id = $"123456/{instanceGuid}",
            AppId = $"{MockedServiceCollection.Org}/{MockedServiceCollection.App}",
            InstanceOwner = new InstanceOwner { PartyId = "123456" },
            Data = [signedElement, unsignedElement],
            Process = new ProcessState { CurrentTask = new ProcessElementInfo { ElementId = "Task_1" } },
        };
        services.Storage.AddInstance(instance);
        foreach (
            (DataElement element, DataType dataType) in new[]
            {
                (signedElement, signedType),
                (unsignedElement, unsignedType),
            }
        )
        {
            element.ContentType = "application/xml";
            FormModel model = new()
            {
                Secret = "hidden",
                Rows = [new FormRow { AltinnRowId = Guid.NewGuid(), Value = "row" }],
            };
            stored[element] = serializer.SerializeToStorage(model, dataType, element).data.ToArray();
            services.Storage.AddDataRaw(Guid.Parse(element.Id), stored[element]);
        }

        InstanceDataUnitOfWork dataMutator = await provider
            .GetRequiredService<InstanceDataUnitOfWorkInitializer>()
            .InitForWorkflowCallback(
                JsonSerializer.Deserialize<Instance>(JsonSerializer.SerializeToUtf8Bytes(instance))
                    ?? throw new InvalidOperationException("The instance did not copy"),
                StorageVersionMetadata.Empty,
                "Task_1",
                language: null
            );
        var (context, _) = CreateContextWithMutator(instance);
        context = context with { InstanceDataMutator = dataMutator };
        var command = ActivatorUtilities.CreateInstance<CommonTaskFinalization>(provider);

        // Act
        var result = await command.Execute(context);

        // Assert
        Assert.IsType<SuccessfulWorkflowEngineCommandResult>(result);
        FormDataChange change = Assert.Single(
            dataMutator.GetDataElementChanges(initializeAltinnRowId: false).FormDataChanges
        );
        Assert.Equal(unsignedElement.Id, change.DataElementIdentifier.Id);
        var signed = (FormModel)await dataMutator.GetFormData(signedElement);
        var unsigned = (FormModel)await dataMutator.GetFormData(unsignedElement);
        Assert.Equal(
            stored[signedElement],
            serializer.SerializeToStorage(signed, signedType, signedElement).data.ToArray()
        );
        Assert.Equal(
            ("hidden", true, null, Guid.Empty),
            (
                signed.Secret,
                signed.Rows?.Single().AltinnRowId != Guid.Empty,
                unsigned.Secret,
                unsigned.Rows?.Single().AltinnRowId
            )
        );
    }

    /// <summary>
    /// The sign action stores a signature whatever the task's type, but SignatureHashValidator runs only for signing
    /// tasks. In a data task with a signatureConfig, the form can change after the user signed it, and process/next
    /// lets the task end without signing again. The archived data must then either match the signature, or be cleaned
    /// as any other form data: here it matches neither.
    /// </summary>
    [Fact]
    public async Task Execute_DataTaskWhoseSignatureNoLongerMatches_StillCleansTheFormData()
    {
        // Arrange
        var services = new MockedServiceCollection();
        services.AppSettings.RemoveHiddenData = true;
        DataType modelType = services.AddDataType<FormModel>("model");
        services.AddLayoutSet(
            modelType,
            """
            {
                "data": {
                    "layout": [
                        {
                            "id": "secret",
                            "type": "Input",
                            "hidden": true,
                            "dataModelBindings": { "simpleBinding": { "dataType": "model", "field": "secret" } }
                        }
                    ]
                }
            }
            """
        );
        services.Mock<IAppResources>().Setup(r => r.GetLayoutSettingsForFolder("Task_1")).Returns(new LayoutSettings());
        services
            .Mock<IDataElementAccessChecker>()
            .Setup(c => c.CanRead(It.IsAny<Instance>(), It.IsAny<DataType>()))
            .ReturnsAsync(true);
        services
            .Mock<IProcessReader>()
            .Setup(r => r.GetAltinnTaskExtension("Task_1"))
            .Returns(
                new AltinnTaskExtension
                {
                    TaskType = "data",
                    SignatureConfiguration = new AltinnSignatureConfiguration
                    {
                        DataTypesToSign = ["model"],
                        SignatureDataType = "signatures",
                    },
                }
            );
        services.Services.AddTransient<ILayoutEvaluatorStateInitializer, LayoutEvaluatorStateInitializer>();
        var instanceGuid = Guid.NewGuid();
        DataElement modelElement = new()
        {
            Id = Guid.NewGuid().ToString(),
            DataType = modelType.Id,
            ContentType = "application/xml",
        };
        services
            .Mock<ISignDocumentManager>()
            .Setup(m =>
                m.GetSignDocuments(
                    It.IsAny<IInstanceDataAccessor>(),
                    It.IsAny<AltinnSignatureConfiguration>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync([
                new SignDocument
                {
                    DataElementSignatures =
                    [
                        new SignDocument.DataElementSignature
                        {
                            DataElementId = modelElement.Id,
                            Sha256Hash = "the hash of the form as it was before the user changed it",
                        },
                    ],
                },
            ]);

        services.Services.AddTransient<TaskFormDataCleaner>();
        await using var provider = services.BuildServiceProvider();

        var serializer = provider.GetRequiredService<ModelSerializationService>();
        var instance = new Instance
        {
            Id = $"123456/{instanceGuid}",
            AppId = $"{MockedServiceCollection.Org}/{MockedServiceCollection.App}",
            InstanceOwner = new InstanceOwner { PartyId = "123456" },
            Data = [modelElement],
            Process = new ProcessState { CurrentTask = new ProcessElementInfo { ElementId = "Task_1" } },
        };
        services.Storage.AddInstance(instance);
        services.Storage.AddDataRaw(
            Guid.Parse(modelElement.Id),
            serializer
                .SerializeToStorage(
                    new FormModel
                    {
                        Secret = "hidden",
                        Rows = [new FormRow { AltinnRowId = Guid.NewGuid(), Value = "row" }],
                    },
                    modelType,
                    modelElement
                )
                .data.ToArray()
        );

        InstanceDataUnitOfWork dataMutator = await provider
            .GetRequiredService<InstanceDataUnitOfWorkInitializer>()
            .InitForWorkflowCallback(
                JsonSerializer.Deserialize<Instance>(JsonSerializer.SerializeToUtf8Bytes(instance))
                    ?? throw new InvalidOperationException("The instance did not copy"),
                StorageVersionMetadata.Empty,
                "Task_1",
                language: null
            );
        var (context, _) = CreateContextWithMutator(instance);
        context = context with { InstanceDataMutator = dataMutator };
        var command = ActivatorUtilities.CreateInstance<CommonTaskFinalization>(provider);

        // Act
        var result = await command.Execute(context);

        // Assert
        Assert.IsType<SuccessfulWorkflowEngineCommandResult>(result);
        var model = (FormModel)await dataMutator.GetFormData(modelElement);
        Assert.Equal((null, Guid.Empty), (model.Secret, model.Rows?.Single().AltinnRowId));
    }
}
