using System.Xml.Serialization;
using Altinn.App.Core.Features;
using Altinn.App.Core.Features.Action;
using Altinn.App.Core.Features.Signing.Services;
using Altinn.App.Core.Helpers.Serialization;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Internal.AppModel;
using Altinn.App.Core.Internal.Data;
using Altinn.App.Core.Internal.Process;
using Altinn.App.Core.Internal.Sign;
using Altinn.App.Core.Internal.Storage;
using Altinn.App.Core.Internal.Validation;
using Altinn.App.Core.Models;
using Altinn.App.Core.Models.Process;
using Altinn.App.Core.Models.Validation;
using Altinn.App.Core.Tests.Internal.Process.TestUtils;
using Altinn.Platform.Storage.Interface.Models;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace Altinn.App.Core.Tests.Internal.Process;

public sealed partial class ProcessEngineTest
{
    public class SignedModel
    {
        public string? Name { get; set; }

        public List<SignedRow>? Rows { get; set; }
    }

    public class SignedRow
    {
        [XmlAttribute("altinnRowId")]
        public Guid AltinnRowId { get; set; }

        public string? Value { get; set; }
    }

    /// <summary>
    /// Storage hashes the form data as it holds it when the user signs, so the cleanup that the end of the task would do
    /// is saved before the sign, once, and stays when validation then refuses the transition. Only the data the sign
    /// covers is cleaned then: the task's other form data waits for the end of the task.
    /// </summary>
    [Fact]
    public async Task Next_SignOfTheTasksOwnFormData_SavesOnlyTheSignedDataCleanedOnceBeforeTheSign()
    {
        // Arrange
        Guid dataGuid = Guid.NewGuid();
        DataElement dataElement = new()
        {
            Id = dataGuid.ToString(),
            InstanceGuid = _instanceGuid.ToString(),
            DataType = "Model",
            ContentType = "application/xml",
        };
        Guid unsignedGuid = Guid.NewGuid();
        DataElement unsignedElement = new()
        {
            Id = unsignedGuid.ToString(),
            InstanceGuid = _instanceGuid.ToString(),
            DataType = "Helpers",
            ContentType = "application/xml",
        };
        Instance instance = CreateTask2Instance();
        instance.Process.CurrentTask.ElementId = "Task2";
        instance.Process.CurrentTask.AltinnTaskType = "signing";
        instance.Data = [dataElement, unsignedElement];
        DataType modelType = new()
        {
            Id = "Model",
            TaskIds = ["Task2"],
            AllowedContentTypes = ["application/xml"],
            AppLogic = new ApplicationLogic { ClassRef = typeof(SignedModel).FullName },
        };
        // Form data of the same task that the task does not sign
        DataType unsignedType = new()
        {
            Id = "Helpers",
            TaskIds = ["Task2"],
            AllowedContentTypes = ["application/xml"],
            AppLogic = new ApplicationLogic { ClassRef = typeof(SignedModel).FullName },
        };

        List<string> events = [];
        StorageInstanceMutationRequest? committedRequest = null;
        IReadOnlyDictionary<string, StorageInstanceMutationContent>? committedContent = null;
        StorageAuthenticationMethod? committedAuthentication = null;

        Mock<IDataClient> dataClient = new(MockBehavior.Strict);
        Mock<IDataClientWithStorageMetadata> dataReads = dataClient.As<IDataClientWithStorageMetadata>();
        Mock<IInstanceMutationClient> mutations = dataClient.As<IInstanceMutationClient>();
        Mock<ISignClient> signClient = new(MockBehavior.Strict);
        signClient
            .Setup(c =>
                c.SignDataElements(
                    It.IsAny<SignatureContext>(),
                    It.IsAny<StorageAuthenticationMethod?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback(() => events.Add("sign"))
            .Returns(Task.CompletedTask);

        var services = new ServiceCollection();
        services.AddSingleton<IDataClient>(dataClient.Object);
        services.AddSingleton<IProcessReader>(
            ProcessTestUtils.SetupProcessReader(
                "signing-task-missing-correspondence.bpmn",
                Path.Join("Features", "Action", "TestData")
            )
        );
        var appMetadata = new ApplicationMetadata("org/app") { DataTypes = [modelType, unsignedType] };
        services.AddSingleton(Mock.Of<IAppMetadata>(m => m.ApplicationMetadata == appMetadata));
        services.AddSingleton(
            Mock.Of<IAppModel>(m => m.GetModelType(typeof(SignedModel).FullName!) == typeof(SignedModel))
        );
        services.AddSingleton(Mock.Of<IAppResources>());
        services.AddSingleton(
            Mock.Of<IDataElementAccessChecker>(c =>
                c.CanRead(It.IsAny<Instance>(), It.IsAny<DataType>()) == Task.FromResult(true)
            )
        );
        services.AddSingleton(signClient.Object);
        services.AddSingleton(Mock.Of<ISigningReceiptService>());
        services.AddSingleton(Mock.Of<ISigningService>());
        services.AddTransient<IUserAction, SigningUserAction>();
        await using var fixture = Fixture.Create(services);

        byte[] storedBytes = fixture
            .ServiceProvider.GetRequiredService<ModelSerializationService>()
            .SerializeToStorage(
                new SignedModel
                {
                    Name = "signed",
                    Rows = [new SignedRow { AltinnRowId = Guid.NewGuid(), Value = "row" }],
                },
                modelType,
                dataElement
            )
            .data.ToArray();
        dataReads
            .Setup(c =>
                c.GetDataBytesWithExpectedBlobVersionId(
                    _instanceOwnerPartyId,
                    _instanceGuid,
                    It.Is<Guid>(id => id == dataGuid || id == unsignedGuid),
                    It.IsAny<StorageAuthenticationMethod?>(),
                    It.IsAny<string?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(storedBytes);
        mutations
            .Setup(c =>
                c.CommitInstanceMutationWithStorageMetadata(
                    _instanceOwnerPartyId,
                    _instanceGuid,
                    It.IsAny<StorageInstanceMutationRequest>(),
                    It.IsAny<IReadOnlyDictionary<string, StorageInstanceMutationContent>>(),
                    It.IsAny<StorageAuthenticationMethod?>(),
                    It.IsAny<StorageWritePreconditions?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback(
                (
                    int _,
                    Guid _,
                    StorageInstanceMutationRequest request,
                    IReadOnlyDictionary<string, StorageInstanceMutationContent> content,
                    StorageAuthenticationMethod? authentication,
                    StorageWritePreconditions? _,
                    CancellationToken _
                ) =>
                {
                    events.Add("commit");
                    committedRequest = request;
                    committedContent = content;
                    committedAuthentication = authentication;
                }
            )
            .ReturnsAsync(() =>
            {
                Instance committed = CreateTask2Instance();
                committed.Process = instance.Process;
                committed.Data = [dataElement, unsignedElement];
                return new InstanceMutationWithStorageMetadata(committed, _storageVersions);
            });
        fixture
            .Mock<IValidationService>()
            .Setup(v =>
                v.ValidateInstanceAtTask(
                    It.IsAny<IInstanceDataAccessor>(),
                    "Task2",
                    It.IsAny<List<string>>(),
                    null,
                    null
                )
            )
            .ReturnsAsync([
                new ValidationIssueWithSource
                {
                    Severity = ValidationIssueSeverity.Error,
                    Code = "refused",
                    Description = "refused",
                    Source = "test",
                },
            ]);

        // Act
        ProcessChangeResult result = await fixture.ProcessEngine.Next(
            new ProcessNextRequest
            {
                Instance = instance,
                InstanceVersions = _storageVersions,
                User = CreateUserClaimsPrincipal(),
                Action = "sign",
                Language = null,
            },
            CancellationToken.None
        );

        // Assert
        Assert.Equal((false, ProcessErrorType.Conflict), (result.Success, result.ErrorType));
        Assert.Equal(["commit", "sign"], events);
        StorageInstanceMutationUpdateDataElement update = Assert.Single(
            Assert.IsType<StorageInstanceMutationRequest>(committedRequest).UpdateDataElements
        );
        Assert.Equal(dataGuid, update.DataElementId);
        StorageInstanceMutationContent content = Assert.IsType<
            IReadOnlyDictionary<string, StorageInstanceMutationContent>
        >(committedContent, exactMatch: false)[update.ContentPartName];
        var saved = (SignedModel)
            fixture
                .ServiceProvider.GetRequiredService<ModelSerializationService>()
                .DeserializeFromStorage(content.Bytes.Span, modelType, dataElement);
        Assert.Equal(
            (StorageAuthenticationMethod.CurrentUser(), "signed", Guid.Empty),
            (committedAuthentication, saved.Name, saved.Rows?.Single().AltinnRowId)
        );
    }
}
