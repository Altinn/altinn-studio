using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Altinn.App.Core.Features;
using Altinn.App.Core.Helpers;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Internal.AppModel;
using Altinn.App.Core.Internal.Data;
using Altinn.App.Core.Internal.Process;
using Altinn.App.Core.Internal.Process.Elements;
using Altinn.App.Core.Internal.Process.Elements.AltinnExtensionProperties;
using Altinn.App.Core.Internal.Storage;
using Altinn.App.Core.Internal.Validation;
using Altinn.App.Core.Internal.WorkflowEngine;
using Altinn.App.Core.Internal.WorkflowEngine.Authentication;
using Altinn.App.Core.Internal.WorkflowEngine.Models;
using Altinn.App.Core.Models;
using Altinn.App.Core.Models.Process;
using Altinn.App.Core.Models.UserAction;
using Altinn.App.Core.Models.Validation;
using Altinn.Platform.Storage.Interface.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Moq;

namespace Altinn.App.Core.Tests.Internal.Process;

/// <summary>
/// Every transition makes the task's form data final and prepares the changes in Storage with the user's token, in
/// the request. The validators see the form data as the user has it, a failed validation discards the prepared
/// changes, and the acquire commits them with its claim until its deadline.
/// </summary>
public sealed partial class ProcessEngineTest
{
    private static readonly DateTimeOffset _preparedAt = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid _preparedMutationId = Guid.Parse("6d2b8f0e-7c1a-4b8e-9e1f-2a3b4c5d6e7f");
    private static readonly Guid _rowId = Guid.Parse("0b8a3f4e-1c2d-4e5f-8a9b-0c1d2e3f4a5b");
    private static readonly Guid _formDataGuid = Guid.Parse("3b5a0c6e-1d1e-4f43-9d55-7a1e2f9b0c11");

    public sealed class RowsModel
    {
        [JsonPropertyName("rows")]
        public List<Row>? Rows { get; set; }
    }

    public sealed class Row
    {
        [JsonPropertyName("altinnRowId")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public Guid AltinnRowId { get; set; }

        [JsonPropertyName("value")]
        public string? Value { get; set; }
    }

    private static readonly DataType _rowsDataType = new()
    {
        Id = "rows",
        AllowedContentTypes = ["application/json"],
        TaskIds = ["Task_1"],
        AppLogic = new ApplicationLogic { ClassRef = typeof(RowsModel).FullName },
    };

    private static readonly DataType _attachmentDataType = new()
    {
        Id = "attachment",
        AllowedContentTypes = ["application/pdf"],
        TaskIds = ["Task_1"],
    };

    /// <summary>
    /// An action that stages a new attachment on the unit of work.
    /// </summary>
    private static IUserAction AttachingAction()
    {
        var action = new Mock<IUserAction>(MockBehavior.Strict);
        action.Setup(a => a.Id).Returns("attach");
        action
            .Setup(a => a.HandleAction(It.IsAny<UserActionContext>()))
            .ReturnsAsync(
                (UserActionContext context) =>
                {
                    context.DataMutator.AddBinaryDataElement(
                        "attachment",
                        "application/pdf",
                        "a.pdf",
                        "%PDF"u8.ToArray()
                    );
                    return UserActionResult.SuccessResult();
                }
            );
        return action.Object;
    }

    /// <summary>
    /// A fixture at <see cref="_preparedAt"/> whose app has a form with a row and an attachment type on Task_1, and whose
    /// Storage prepares whatever it is sent.
    /// </summary>
    private static Fixture PrepareFixture(
        IEnumerable<IUserAction>? userActions = null,
        Action<IServiceCollection>? configureServices = null
    )
    {
        var services = new ServiceCollection();
        services.AddSingleton<TimeProvider>(new FakeTimeProvider(_preparedAt));
        configureServices?.Invoke(services);
        Fixture fixture = Fixture.Create(services, userActions: userActions);
        fixture
            .Mock<IAppMetadata>()
            .Setup(x => x.ApplicationMetadata)
            .Returns(new ApplicationMetadata("org/app") { DataTypes = [_rowsDataType, _attachmentDataType] });
        fixture.Mock<IAppModel>().Setup(m => m.GetModelType(It.IsAny<string>())).Returns(typeof(RowsModel));
        fixture.Mock<IAppResources>().Setup(r => r.GetLayoutSettingsForFolder("Task_1")).Returns((LayoutSettings?)null);
        fixture
            .Mock<IDataClientWithStorageMetadata>()
            .Setup(c =>
                c.GetDataBytesWithExpectedBlobVersionId(
                    _instanceOwnerPartyId,
                    _instanceGuid,
                    _formDataGuid,
                    It.IsAny<StorageAuthenticationMethod?>(),
                    It.IsAny<string?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(
                JsonSerializer.SerializeToUtf8Bytes(
                    new RowsModel { Rows = [new Row { AltinnRowId = _rowId, Value = "a" }] }
                )
            );
        fixture
            .Mock<IInstanceMutationClient>()
            .Setup(c =>
                c.PrepareInstanceMutation(
                    _instanceOwnerPartyId,
                    _instanceGuid,
                    It.IsAny<StorageInstanceMutationPrepareRequest>(),
                    It.IsAny<IReadOnlyDictionary<string, StorageInstanceMutationContent>>(),
                    It.IsAny<StorageAuthenticationMethod>(),
                    It.IsAny<StorageWritePreconditions>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(
                (
                    int _,
                    Guid _,
                    StorageInstanceMutationPrepareRequest prepare,
                    IReadOnlyDictionary<string, StorageInstanceMutationContent> _,
                    StorageAuthenticationMethod _,
                    StorageWritePreconditions _,
                    CancellationToken _
                ) =>
                {
                    Instance wouldBe = FormInstance();
                    List<Guid> created = [.. prepare.CreateDataElements.Select(_ => Guid.NewGuid())];
                    wouldBe.Data.AddRange(
                        created.Select(id => new DataElement { Id = id.ToString(), DataType = "attachment" })
                    );
                    return new PreparedInstanceMutation(_preparedMutationId, wouldBe, created, SignDocument: null);
                }
            );
        fixture
            .Mock<IInstanceMutationClient>()
            .Setup(c =>
                c.DiscardPreparedInstanceMutation(
                    _instanceOwnerPartyId,
                    _instanceGuid,
                    _preparedMutationId,
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(Task.CompletedTask);
        Instance moved = CreateTask2Instance();
        SetupWorkflowResult(
            fixture,
            moved,
            _storageVersions with
            {
                InstanceVersion = _storageVersions.InstanceVersion + 2,
            }
        );
        return fixture;
    }

    private static Instance FormInstance()
    {
        Instance instance = CreateTask1Instance();
        instance.Data =
        [
            new DataElement
            {
                Id = _formDataGuid.ToString(),
                InstanceGuid = _instanceGuid.ToString(),
                DataType = "rows",
                ContentType = "application/json",
                BlobVersionId = "1",
            },
        ];
        return instance;
    }

    private static ProcessNextRequest NextRequest(Instance instance, string? action = null) =>
        new()
        {
            Instance = instance,
            InstanceVersions = _storageVersions,
            User = CreateUserClaimsPrincipal(),
            Action = action,
            Language = null,
        };

    private static List<IInvocation> Enqueues(Fixture fixture) =>
        [
            .. fixture
                .Mock<IWorkflowEngineService>()
                .Invocations.Where(invocation =>
                    invocation.Method.Name == nameof(IWorkflowEngineService.EnqueueAndWaitForProcessNext)
                ),
        ];

    private static void VerifyDiscarded(Fixture fixture, Times times) =>
        fixture
            .Mock<IInstanceMutationClient>()
            .Verify(
                c =>
                    c.DiscardPreparedInstanceMutation(
                        _instanceOwnerPartyId,
                        _instanceGuid,
                        _preparedMutationId,
                        It.IsAny<CancellationToken>()
                    ),
                times
            );

    /// <summary>
    /// The validators and gateways see the rows as the user has them, while the prepare and the workflow get them as
    /// task end leaves them, without row ids.
    /// </summary>
    [Fact]
    public async Task Next_ValidatorsAndGatewaysSeeTheUsersFormData_WhileTheTransitionCommitsItFinal()
    {
        await using Fixture fixture = PrepareFixture();
        Guid? validatedRowId = null;
        fixture
            .Mock<IValidationService>()
            .Setup(v => v.ValidateInstanceAtTask(It.IsAny<IInstanceDataAccessor>(), "Task_1", null, null, null))
            .Returns(
                async (IInstanceDataAccessor dataAccessor, string _, List<string>? _, bool? _, string? _) =>
                {
                    var model = (RowsModel)await dataAccessor.GetFormData(new DataElementIdentifier(_formDataGuid));
                    validatedRowId = model.Rows?.Single().AltinnRowId;
                    return [];
                }
            );
        Guid? gatewayRowId = null;
        fixture
            .Mock<IProcessNavigator>()
            .Setup(n => n.GetNextTask(It.IsAny<IInstanceDataAccessor>(), "Task_1", null))
            .Returns(
                async (IInstanceDataAccessor dataAccessor, string _, string? _) =>
                {
                    var model = (RowsModel)await dataAccessor.GetFormData(new DataElementIdentifier(_formDataGuid));
                    gatewayRowId = model.Rows?.Single().AltinnRowId;
                    return new ProcessTask { Id = "Task_2" };
                }
            );

        ProcessChangeResult result = await fixture.ProcessEngine.Next(NextRequest(FormInstance()));

        Assert.True(result.Success);
        Assert.Equal(_rowId, validatedRowId);
        Assert.Equal(_rowId, gatewayRowId);
        IInvocation prepare = Assert.Single(
            fixture.Mock<IInstanceMutationClient>().Invocations,
            invocation => invocation.Method.Name == nameof(IInstanceMutationClient.PrepareInstanceMutation)
        );
        var preparedContent = (IReadOnlyDictionary<string, StorageInstanceMutationContent>)prepare.Arguments[3];
        var preparedWith = (StorageAuthenticationMethod)prepare.Arguments[4];
        var prepareRequest = (StorageInstanceMutationPrepareRequest)prepare.Arguments[2];
        StorageInstanceMutationUpdateDataElement update = Assert.Single(prepareRequest.UpdateDataElements);
        Assert.Equal(_formDataGuid, update.DataElementId);
        RowsModel? prepared = JsonSerializer.Deserialize<RowsModel>(preparedContent[update.ContentPartName].Bytes.Span);
        Assert.Equal(Guid.Empty, prepared?.Rows?.Single().AltinnRowId);
        Assert.Equal(StorageAuthenticationMethod.CurrentUser(), preparedWith);

        IInvocation enqueue = Assert.Single(Enqueues(fixture));
        Assert.Equal(
            new TransitionCommit(
                new PreparedMutationCommit(_preparedMutationId, _preparedAt + ProcessingStatusAcquirer.CommitWindow),
                RequestFinalizedTask: true
            ),
            enqueue.Arguments[4]
        );
        WorkflowCallbackState state =
            JsonSerializer.Deserialize<WorkflowCallbackState>(
                fixture
                    .ServiceProvider.GetRequiredService<WorkflowStateSigner>()
                    .Verify((string)enqueue.Arguments[2], SigningDomain.CallbackState)
            ) ?? throw new InvalidOperationException("The captured state could not be read.");
        FormDataEntry captured = Assert.Single(state.FormData);
        Assert.Equal(Guid.Empty, captured.Data.Deserialize<RowsModel>()?.Rows?.Single().AltinnRowId);
        Assert.Equal(_storageVersions.InstanceVersion, state.InstanceVersion);
        VerifyDiscarded(fixture, Times.Never());
    }

    /// <summary>
    /// A reject abandons the task without ending it, so the request leaves its form data alone and prepares nothing.
    /// </summary>
    [Fact]
    public async Task Next_WithAReject_LeavesTheTasksFormDataAlone()
    {
        await using Fixture fixture = PrepareFixture();
        fixture
            .Mock<IProcessReader>()
            .Setup(r => r.GetAltinnTaskExtension("Task_1"))
            .Returns(new AltinnTaskExtension { AltinnActions = [new AltinnAction("reject")] });
        fixture
            .Mock<IProcessNavigator>()
            .Setup(n => n.GetNextTask(It.IsAny<IInstanceDataAccessor>(), "Task_1", "reject"))
            .ReturnsAsync(new ProcessTask { Id = "Task_2" });

        ProcessChangeResult result = await fixture.ProcessEngine.Next(NextRequest(FormInstance(), "reject"));

        Assert.True(result.Success);
        fixture
            .Mock<IInstanceMutationClient>()
            .Verify(
                c =>
                    c.PrepareInstanceMutation(
                        It.IsAny<int>(),
                        It.IsAny<Guid>(),
                        It.IsAny<StorageInstanceMutationPrepareRequest>(),
                        It.IsAny<IReadOnlyDictionary<string, StorageInstanceMutationContent>>(),
                        It.IsAny<StorageAuthenticationMethod>(),
                        It.IsAny<StorageWritePreconditions>(),
                        It.IsAny<CancellationToken>()
                    ),
                Times.Never()
            );
        Assert.Equal(
            new TransitionCommit(Prepared: null, RequestFinalizedTask: false),
            Assert.Single(Enqueues(fixture)).Arguments[4]
        );
    }

    /// <summary>
    /// With nothing to prepare, the acquire claims alone, without a deadline.
    /// </summary>
    [Fact]
    public async Task Next_WithNothingToPrepare_HasTheAcquireClaimAloneWithoutADeadline()
    {
        await using Fixture fixture = PrepareFixture();

        ProcessChangeResult result = await fixture.ProcessEngine.Next(NextRequest(CreateTask1Instance()));

        Assert.True(result.Success);
        Assert.DoesNotContain(
            fixture.Mock<IInstanceMutationClient>().Invocations,
            invocation => invocation.Method.Name == nameof(IInstanceMutationClient.PrepareInstanceMutation)
        );
        Assert.Equal(
            new TransitionCommit(Prepared: null, RequestFinalizedTask: true),
            Assert.Single(Enqueues(fixture)).Arguments[4]
        );
    }

    /// <summary>
    /// The acquire's deadline starts as it is enqueued, so validation that takes longer than the commit window does not
    /// leave the acquire past its deadline before it starts.
    /// </summary>
    [Fact]
    public async Task Next_AfterSlowValidation_StartsTheAcquiresDeadlineAtTheEnqueue()
    {
        await using Fixture fixture = PrepareFixture();
        var clock = (FakeTimeProvider)fixture.ServiceProvider.GetRequiredService<TimeProvider>();
        fixture
            .Mock<IValidationService>()
            .Setup(v => v.ValidateInstanceAtTask(It.IsAny<IInstanceDataAccessor>(), "Task_1", null, null, null))
            .ReturnsAsync(() =>
            {
                clock.Advance(TimeSpan.FromSeconds(30));
                return [];
            });

        ProcessChangeResult result = await fixture.ProcessEngine.Next(NextRequest(FormInstance()));

        Assert.True(result.Success);
        var commit = Assert.IsType<TransitionCommit>(Assert.Single(Enqueues(fixture)).Arguments[4]);
        Assert.Equal(
            _preparedAt + TimeSpan.FromSeconds(30) + ProcessingStatusAcquirer.CommitWindow,
            commit.Prepared?.Deadline
        );
    }

    /// <summary>
    /// Form data of the ending task that the action creates is made final with the rest.
    /// </summary>
    [Fact]
    public async Task Next_FormDataTheActionCreates_IsPreparedFinal()
    {
        var action = new Mock<IUserAction>(MockBehavior.Strict);
        action.Setup(a => a.Id).Returns("create");
        action
            .Setup(a => a.HandleAction(It.IsAny<UserActionContext>()))
            .ReturnsAsync(
                (UserActionContext context) =>
                {
                    context.DataMutator.AddFormDataElement(
                        _rowsDataType.Id,
                        new RowsModel { Rows = [new Row { AltinnRowId = _rowId, Value = "b" }] }
                    );
                    return UserActionResult.SuccessResult();
                }
            );
        await using Fixture fixture = PrepareFixture([action.Object]);
        fixture.Mock<IAppModel>().Setup(m => m.Create(It.IsAny<string>())).Returns(() => new RowsModel());

        ProcessChangeResult result = await fixture.ProcessEngine.Next(NextRequest(CreateTask1Instance(), "create"));

        Assert.True(result.Success);
        IInvocation prepare = Assert.Single(
            fixture.Mock<IInstanceMutationClient>().Invocations,
            invocation => invocation.Method.Name == nameof(IInstanceMutationClient.PrepareInstanceMutation)
        );
        var prepareRequest = (StorageInstanceMutationPrepareRequest)prepare.Arguments[2];
        var preparedContent = (IReadOnlyDictionary<string, StorageInstanceMutationContent>)prepare.Arguments[3];
        StorageInstanceMutationCreateDataElement create = Assert.Single(prepareRequest.CreateDataElements);
        RowsModel? created = JsonSerializer.Deserialize<RowsModel>(preparedContent[create.ContentPartName].Bytes.Span);
        Assert.Equal(Guid.Empty, created?.Rows?.Single().AltinnRowId);
    }

    /// <summary>
    /// An action that writes as the service owner, in a task whose cleanup changes the form, moves on: the prepare goes
    /// as the service owner, which writes the cleanup's change too.
    /// </summary>
    [Fact]
    public async Task Next_WhenTheActionWritesAsTheServiceOwnerAndTheCleanupChangesTheForm_MovesOn()
    {
        var action = new Mock<IUserAction>(MockBehavior.Strict);
        action.Setup(a => a.Id).Returns("attach");
        action
            .Setup(a => a.HandleAction(It.IsAny<UserActionContext>()))
            .ReturnsAsync(
                (UserActionContext context) =>
                {
                    context.DataMutator.OverrideAuthenticationMethod(
                        _attachmentDataType,
                        StorageAuthenticationMethod.ServiceOwner()
                    );
                    context.DataMutator.AddBinaryDataElement(
                        "attachment",
                        "application/pdf",
                        "a.pdf",
                        "%PDF"u8.ToArray()
                    );
                    return UserActionResult.SuccessResult();
                }
            );
        await using Fixture fixture = PrepareFixture([action.Object]);

        ProcessChangeResult result = await fixture.ProcessEngine.Next(NextRequest(FormInstance(), "attach"));

        Assert.True(result.Success, result.ErrorMessage);
        IInvocation prepare = Assert.Single(
            fixture.Mock<IInstanceMutationClient>().Invocations,
            invocation => invocation.Method.Name == nameof(IInstanceMutationClient.PrepareInstanceMutation)
        );
        var prepareRequest = (StorageInstanceMutationPrepareRequest)prepare.Arguments[2];
        Assert.Single(prepareRequest.CreateDataElements);
        Assert.Equal(_formDataGuid, Assert.Single(prepareRequest.UpdateDataElements).DataElementId);
        Assert.Equal(StorageAuthenticationMethod.ServiceOwner(), prepare.Arguments[4]);
    }

    /// <summary>
    /// The action's write is prepared, not saved, so a failed validation leaves nothing behind.
    /// </summary>
    [Fact]
    public async Task Next_WhenValidationFails_DiscardsWhatTheActionWroteAndEnqueuesNothing()
    {
        await using Fixture fixture = PrepareFixture([AttachingAction()]);
        fixture
            .Mock<IValidationService>()
            .Setup(v => v.ValidateInstanceAtTask(It.IsAny<IInstanceDataAccessor>(), "Task_1", null, null, null))
            .ReturnsAsync([
                ValidationIssueWithSource.FromIssue(
                    new ValidationIssue { Code = "invalid", Severity = ValidationIssueSeverity.Error },
                    "test",
                    noIncrementalUpdates: true
                ),
            ]);

        ProcessChangeResult result = await fixture.ProcessEngine.Next(NextRequest(CreateTask1Instance(), "attach"));

        Assert.False(result.Success);
        Assert.Equal(ProcessErrorType.Conflict, result.ErrorType);
        Assert.Equal("invalid", Assert.Single(result.ValidationIssues ?? []).Code);
        IInvocation prepare = Assert.Single(
            fixture.Mock<IInstanceMutationClient>().Invocations,
            invocation => invocation.Method.Name == nameof(IInstanceMutationClient.PrepareInstanceMutation)
        );
        Assert.Single(((StorageInstanceMutationPrepareRequest)prepare.Arguments[2]).CreateDataElements);
        VerifyDiscarded(fixture, Times.Once());
        Assert.Empty(Enqueues(fixture));
    }

    [Fact]
    public async Task Next_WhenTheTransitionCannotBeComputedAfterThePrepare_DiscardsIt()
    {
        await using Fixture fixture = PrepareFixture([AttachingAction()]);
        fixture
            .Mock<IProcessNavigator>()
            .Setup(n => n.GetNextTask(It.IsAny<IInstanceDataAccessor>(), "Task_1", "attach"))
            .ThrowsAsync(new ProcessException("No outgoing flow."));

        ProcessChangeResult result = await fixture.ProcessEngine.Next(NextRequest(CreateTask1Instance(), "attach"));

        Assert.False(result.Success);
        Assert.Equal(ProcessErrorType.Internal, result.ErrorType);
        VerifyDiscarded(fixture, Times.Once());
        Assert.Empty(Enqueues(fixture));
    }

    [Fact]
    public async Task Next_WhenAValidatorThrowsAfterThePrepare_DiscardsIt()
    {
        await using Fixture fixture = PrepareFixture([AttachingAction()]);
        fixture
            .Mock<IValidationService>()
            .Setup(v => v.ValidateInstanceAtTask(It.IsAny<IInstanceDataAccessor>(), "Task_1", null, null, null))
            .ThrowsAsync(new InvalidOperationException("A validator failed."));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            fixture.ProcessEngine.Next(NextRequest(CreateTask1Instance(), "attach"))
        );

        VerifyDiscarded(fixture, Times.Once());
        Assert.Empty(Enqueues(fixture));
    }

    [Fact]
    public async Task Next_WhenTheRequestIsCancelledWhileTheTransitionIsComputed_DiscardsIt()
    {
        await using Fixture fixture = PrepareFixture([AttachingAction()]);
        fixture
            .Mock<IProcessNavigator>()
            .Setup(n => n.GetNextTask(It.IsAny<IInstanceDataAccessor>(), "Task_1", "attach"))
            .ThrowsAsync(new OperationCanceledException());

        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            fixture.ProcessEngine.Next(NextRequest(CreateTask1Instance(), "attach"))
        );

        VerifyDiscarded(fixture, Times.Once());
        Assert.Empty(Enqueues(fixture));
    }

    [Fact]
    public async Task Next_WhenTheStateCannotBeCapturedBeforeTheEnqueue_DiscardsIt()
    {
        var secrets = new Mock<IWorkflowCallbackSecretProvider>(MockBehavior.Strict);
        secrets.Setup(p => p.GetSigningSecret()).Throws(new InvalidOperationException("No signing code."));
        await using Fixture fixture = PrepareFixture(
            [AttachingAction()],
            services => services.AddSingleton(secrets.Object)
        );

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            fixture.ProcessEngine.Next(NextRequest(CreateTask1Instance(), "attach"))
        );

        VerifyDiscarded(fixture, Times.Once());
        Assert.Empty(Enqueues(fixture));
    }

    /// <summary>
    /// An enqueue that fails may still have created the acquire, which commits the prepared mutation or discards it
    /// past its deadline, so the request leaves it alone.
    /// </summary>
    [Fact]
    public async Task Next_WhenTheEnqueueThrows_LeavesThePreparedMutationToTheAcquire()
    {
        await using Fixture fixture = PrepareFixture([AttachingAction()]);
        fixture
            .Mock<IWorkflowEngineService>()
            .Setup(service =>
                service.EnqueueAndWaitForProcessNext(
                    It.IsAny<Instance>(),
                    It.IsAny<StorageVersionMetadata>(),
                    It.IsAny<string>(),
                    It.IsAny<ProcessStateChange>(),
                    It.IsAny<TransitionCommit>(),
                    It.IsAny<string?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ThrowsAsync(new HttpRequestException("The engine did not answer."));

        await Assert.ThrowsAsync<HttpRequestException>(() =>
            fixture.ProcessEngine.Next(NextRequest(CreateTask1Instance(), "attach"))
        );

        VerifyDiscarded(fixture, Times.Never());
        Assert.Single(Enqueues(fixture));
    }

    [Theory]
    [InlineData(HttpStatusCode.PreconditionFailed, "instance_version_mismatch", true)]
    [InlineData(HttpStatusCode.Conflict, StorageProcessStatusConflictException.ErrorCode, true)]
    [InlineData(HttpStatusCode.Forbidden, "instance_forbidden", false)]
    public async Task Next_WhenStorageRefusesThePrepare_AnswersWhyAndEnqueuesNothing(
        HttpStatusCode status,
        string type,
        bool instanceChanged
    )
    {
        await using Fixture fixture = PrepareFixture([AttachingAction()]);
        var response = new HttpResponseMessage(status)
        {
            Content = new StringContent($$"""{"type":"{{type}}"}""", Encoding.UTF8, "application/problem+json"),
        };
        PlatformHttpException refusal =
            await StorageProcessStatusConflictException.TryCreate(response, CancellationToken.None)
            ?? await PlatformHttpException.Create(response);
        fixture
            .Mock<IInstanceMutationClient>()
            .Setup(c =>
                c.PrepareInstanceMutation(
                    _instanceOwnerPartyId,
                    _instanceGuid,
                    It.IsAny<StorageInstanceMutationPrepareRequest>(),
                    It.IsAny<IReadOnlyDictionary<string, StorageInstanceMutationContent>>(),
                    It.IsAny<StorageAuthenticationMethod>(),
                    It.IsAny<StorageWritePreconditions>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ThrowsAsync(refusal);

        ProcessChangeResult result = await fixture.ProcessEngine.Next(NextRequest(CreateTask1Instance(), "attach"));

        Assert.False(result.Success);
        Assert.Equal(instanceChanged ? ProcessErrorType.Conflict : ProcessErrorType.Unauthorized, result.ErrorType);
        Assert.Equal(instanceChanged ? ProcessNextState.InstanceChanged : null, result.ProcessNextState);
        VerifyDiscarded(fixture, Times.Never());
        Assert.Empty(Enqueues(fixture));
    }
}
