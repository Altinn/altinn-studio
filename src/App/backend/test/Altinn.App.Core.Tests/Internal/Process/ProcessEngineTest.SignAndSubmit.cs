using System.Net;
using System.Security.Claims;
using System.Text.Json;
using Altinn.App.Core.Constants;
using Altinn.App.Core.Features;
using Altinn.App.Core.Features.Validation.Default;
using Altinn.App.Core.Helpers;
using Altinn.App.Core.Internal.Data;
using Altinn.App.Core.Internal.Process;
using Altinn.App.Core.Internal.Sign;
using Altinn.App.Core.Internal.Storage;
using Altinn.App.Core.Internal.Validation;
using Altinn.App.Core.Internal.WorkflowEngine;
using Altinn.App.Core.Models;
using Altinn.App.Core.Models.Process;
using Altinn.App.Core.Models.UserAction;
using Altinn.App.Core.Models.Validation;
using Altinn.Platform.Storage.Interface.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Signee = Altinn.App.Core.Internal.Sign.Signee;

namespace Altinn.App.Core.Tests.Internal.Process;

/// <summary>
/// A task that signs its own form data is signed by submitting it. The request makes the data final, prepares the sign
/// with the user's token together with it, validates the instance as the sign leaves it, and the acquire commits the
/// sign with its claim.
/// </summary>
public sealed partial class ProcessEngineTest
{
    private const string SignDocumentId = "9e7d0000-0000-4000-8000-000000000001";

    private static SignatureContext SignAndSubmitSign() =>
        new(
            new InstanceIdentifier(_instanceOwnerPartyId, _instanceGuid),
            "Task_2",
            "signatures",
            new Signee { UserId = "1337", PersonNumber = "22927774937" },
            new List<DataElementSignature>()
        );

    private static IUserAction DeferringSignAction(
        Func<IReadOnlyDictionary<Guid, ReadOnlyMemory<byte>>, CancellationToken, Task>? afterSubmit = null,
        SignatureContext? signature = null
    )
    {
        var userActionMock = new Mock<IUserAction>(MockBehavior.Strict);
        userActionMock.Setup(u => u.Id).Returns("sign");
        userActionMock
            .Setup(u => u.HandleAction(It.IsAny<UserActionContext>()))
            .Returns(
                (UserActionContext context) =>
                {
                    context.SignAndSubmit?.Defer(signature ?? SignAndSubmitSign(), afterSubmit);
                    return Task.FromResult(UserActionResult.SuccessResult());
                }
            );
        return userActionMock.Object;
    }

    private static ProcessNextRequest SignRequest() =>
        new()
        {
            Instance = CreateTask2Instance(),
            User = new ClaimsPrincipal(),
            Action = "sign",
            Language = null,
            InstanceVersions = _storageVersions,
        };

    /// <summary>
    /// A fixture whose Storage prepares the sign, and whose engine answers the acquire with <paramref name="result"/>.
    /// </summary>
    private static Fixture SignAndSubmitFixture(
        Func<Instance, StorageVersionMetadata, ProcessNextWorkflowResult> result,
        Func<IReadOnlyDictionary<Guid, ReadOnlyMemory<byte>>, CancellationToken, Task>? afterSubmit = null,
        SignatureContext? signature = null
    )
    {
        Fixture fixture = PrepareFixture([DeferringSignAction(afterSubmit, signature)]);
        fixture
            .Mock<IInstanceMutationClient>()
            .Setup(client =>
                client.PrepareInstanceMutation(
                    _instanceOwnerPartyId,
                    _instanceGuid,
                    It.IsAny<StorageInstanceMutationPrepareRequest>(),
                    It.IsAny<IReadOnlyDictionary<string, StorageInstanceMutationContent>>(),
                    It.IsAny<StorageAuthenticationMethod>(),
                    It.IsAny<StorageWritePreconditions>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(() =>
            {
                Instance wouldBe = CreateTask2Instance();
                wouldBe.Data = [new DataElement { Id = SignDocumentId, DataType = "signatures" }];
                return new PreparedInstanceMutation(
                    _preparedMutationId,
                    wouldBe,
                    [],
                    new SignDocument { Id = SignDocumentId, InstanceGuid = _instanceGuid.ToString() }
                );
            });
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
            .ReturnsAsync(
                (
                    Instance instance,
                    StorageVersionMetadata versions,
                    string _,
                    ProcessStateChange _,
                    TransitionCommit _,
                    string? _,
                    CancellationToken _
                ) => result(instance, versions)
            );
        return fixture;
    }

    private static ProcessNextWorkflowResult Ended(Instance _, StorageVersionMetadata versions) =>
        new(CreateEndedInstance(), versions with { InstanceVersion = versions.InstanceVersion + 3 }, Failure: null);

    [Fact]
    public async Task Next_SignAndSubmit_PreparesTheSignWithTheUsersToken_AndTheAcquireCommitsIt()
    {
        await using Fixture fixture = SignAndSubmitFixture(Ended);

        ProcessChangeResult result = await fixture.ProcessEngine.Next(SignRequest(), CancellationToken.None);

        Assert.True(result.Success);
        IInvocation prepare = Assert.Single(
            fixture.Mock<IInstanceMutationClient>().Invocations,
            invocation => invocation.Method.Name == nameof(IInstanceMutationClient.PrepareInstanceMutation)
        );
        SignRequest? sign = ((StorageInstanceMutationPrepareRequest)prepare.Arguments[2]).Sign;
        Assert.NotNull(sign);
        Assert.Equal("1337", sign.Signee.UserId);
        Assert.Equal("22927774937", sign.Signee.PersonNumber);
        Assert.Equal("signatures", sign.SignatureDocumentDataType);
        Assert.Equal("Task_2", sign.GeneratedFromTask);
        Assert.Equal(StorageAuthenticationMethod.CurrentUser(), prepare.Arguments[4]);
        Assert.Equal(
            _storageVersions.InstanceVersion,
            ((StorageWritePreconditions)prepare.Arguments[5]).InstanceVersion
        );
        Assert.Equal(
            new TransitionCommit(
                new PreparedMutationCommit(_preparedMutationId, _preparedAt + ProcessingStatusAcquirer.CommitWindow),
                RequestFinalizedTask: true
            ),
            Assert.Single(Enqueues(fixture)).Arguments[4]
        );
        VerifyDiscarded(fixture, Times.Never());
    }

    /// <summary>
    /// The validators see the new signature, which Storage shows nobody until the acquire commits it.
    /// </summary>
    [Fact]
    public async Task Next_SignAndSubmit_ValidatesTheInstanceAsTheSignLeavesIt()
    {
        SignDocument? signDocumentSeen = null;
        await using Fixture fixture = SignAndSubmitFixture(Ended);
        fixture
            .Mock<IValidationService>()
            .Setup(service =>
                service.ValidateInstanceAtTask(
                    It.IsAny<IInstanceDataAccessor>(),
                    "Task_2",
                    It.IsAny<List<string>?>(),
                    It.IsAny<bool?>(),
                    It.IsAny<string?>()
                )
            )
            .Returns(
                async (IInstanceDataAccessor dataAccessor, string _, List<string>? _, bool? _, string? _) =>
                {
                    // The test Storage serves no data, so the sign document can only come from memory.
                    ReadOnlyMemory<byte> signDocument = await dataAccessor.GetBinaryData(
                        new DataElementIdentifier(SignDocumentId)
                    );
                    signDocumentSeen = JsonSerializer.Deserialize<SignDocument>(
                        signDocument.Span,
                        JsonSerializerOptions.Web
                    );
                    return [];
                }
            );

        ProcessChangeResult result = await fixture.ProcessEngine.Next(SignRequest(), CancellationToken.None);

        Assert.True(result.Success);
        Assert.Equal(SignDocumentId, signDocumentSeen?.Id);
    }

    /// <summary>
    /// The validators see the new signature, so no issue is left out, not even one about too few signatures.
    /// </summary>
    [Fact]
    public async Task Next_SignAndSubmit_WhenValidationFails_DiscardsThePreparedSignAndAnswersWithTheIssues()
    {
        bool receiptSent = false;
        await using Fixture fixture = SignAndSubmitFixture(
            Ended,
            afterSubmit: (_, _) =>
            {
                receiptSent = true;
                return Task.CompletedTask;
            }
        );
        fixture
            .Mock<IValidationService>()
            .Setup(service =>
                service.ValidateInstanceAtTask(
                    It.IsAny<IInstanceDataAccessor>(),
                    "Task_2",
                    It.IsAny<List<string>?>(),
                    It.IsAny<bool?>(),
                    It.IsAny<string?>()
                )
            )
            .ReturnsAsync([
                ValidationIssueWithSource.FromIssue(
                    BuiltInValidationIssues.TooFewDataElements(minCount: 1, dataType: "signatures"),
                    "DefaultTaskValidator",
                    noIncrementalUpdates: true
                ),
            ]);

        ProcessChangeResult result = await fixture.ProcessEngine.Next(SignRequest(), CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(ProcessErrorType.Conflict, result.ErrorType);
        Assert.Equal(
            ValidationIssueCodes.InstanceCodes.TooFewDataElementsOfType,
            Assert.Single(result.ValidationIssues ?? []).Code
        );
        Assert.False(receiptSent);
        VerifyDiscarded(fixture, Times.Once());
        Assert.Empty(Enqueues(fixture));
    }

    [Fact]
    public async Task Next_SignAndSubmit_WhenTheSignedFormDataCannotBeReadForTheReceipt_DiscardsThePreparedSign()
    {
        bool receiptSent = false;
        SignatureContext signature = SignAndSubmitSign();
        signature.DataElementSignatures.Add(new DataElementSignature("00000000-0000-4000-8000-0000000000ff"));
        await using Fixture fixture = SignAndSubmitFixture(
            Ended,
            afterSubmit: (_, _) =>
            {
                receiptSent = true;
                return Task.CompletedTask;
            },
            signature
        );

        ProcessChangeResult result = await fixture.ProcessEngine.Next(SignRequest(), CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(ProcessErrorType.Internal, result.ErrorType);
        Assert.False(receiptSent);
        VerifyDiscarded(fixture, Times.Once());
        Assert.Empty(Enqueues(fixture));
    }

    [Fact]
    public async Task Next_SignAndSubmit_WhenTheInstanceChangedBeforeThePrepare_AnswersInstanceChanged()
    {
        await using Fixture fixture = SignAndSubmitFixture(Ended);
        fixture
            .Mock<IInstanceMutationClient>()
            .Setup(client =>
                client.PrepareInstanceMutation(
                    _instanceOwnerPartyId,
                    _instanceGuid,
                    It.IsAny<StorageInstanceMutationPrepareRequest>(),
                    It.IsAny<IReadOnlyDictionary<string, StorageInstanceMutationContent>>(),
                    It.IsAny<StorageAuthenticationMethod>(),
                    It.IsAny<StorageWritePreconditions>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ThrowsAsync(new PlatformHttpException(HttpStatusCode.PreconditionFailed, "instance_version_mismatch"));

        ProcessChangeResult result = await fixture.ProcessEngine.Next(SignRequest(), CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(ProcessNextState.InstanceChanged, result.ProcessNextState);
        VerifyDiscarded(fixture, Times.Never());
        Assert.Empty(Enqueues(fixture));
    }

    [Fact]
    public async Task Next_SignAndSubmit_WhenTheCommitLosesTheRace_AnswersInstanceChanged()
    {
        bool receiptSent = false;
        await using Fixture fixture = SignAndSubmitFixture(
            (_, versions) =>
                new ProcessNextWorkflowResult(
                    CreateTask2Instance(),
                    versions with
                    {
                        InstanceVersion = versions.InstanceVersion + 1,
                    },
                    Failure: null
                ),
            afterSubmit: (_, _) =>
            {
                receiptSent = true;
                return Task.CompletedTask;
            }
        );

        ProcessChangeResult result = await fixture.ProcessEngine.Next(SignRequest(), CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(ProcessNextState.InstanceChanged, result.ProcessNextState);
        Assert.False(receiptSent);
    }

    /// <summary>
    /// The acquire found the prepared sign gone, past its deadline or expired, so nothing was committed and the
    /// instance is still at the versions the sign was prepared at.
    /// </summary>
    [Fact]
    public async Task Next_SignAndSubmit_WhenTheSignIsAbandoned_AnswersThatNothingChangedAndSendsNoReceipt()
    {
        bool receiptSent = false;
        await using Fixture fixture = SignAndSubmitFixture(
            (_, versions) => new ProcessNextWorkflowResult(CreateTask2Instance(), versions, Failure: null),
            afterSubmit: (_, _) =>
            {
                receiptSent = true;
                return Task.CompletedTask;
            }
        );

        ProcessChangeResult result = await fixture.ProcessEngine.Next(SignRequest(), CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(ProcessNextState.Abandoned, result.ProcessNextState);
        Assert.False(receiptSent);
    }

    /// <summary>
    /// The receipt attaches the form data as it was signed, after the cleanup, not as the user had it.
    /// </summary>
    [Fact]
    public async Task Next_SignAndSubmit_SendsTheReceiptWithTheFormDataAsSigned()
    {
        RowsModel? inReceipt = null;
        await using Fixture fixture = PrepareFixture([
            DeferringSignAction(
                (committedContent, _) =>
                {
                    inReceipt = JsonSerializer.Deserialize<RowsModel>(committedContent[_formDataGuid].Span);
                    return Task.CompletedTask;
                },
                new SignatureContext(
                    new InstanceIdentifier(_instanceOwnerPartyId, _instanceGuid),
                    "Task_1",
                    "signatures",
                    new Signee { UserId = "1337", PersonNumber = "22927774937" },
                    new DataElementSignature(_formDataGuid.ToString())
                )
            ),
        ]);

        ProcessChangeResult result = await fixture.ProcessEngine.Next(
            NextRequest(FormInstance(), "sign"),
            CancellationToken.None
        );

        Assert.True(result.Success);
        Row row = Assert.Single(inReceipt?.Rows ?? []);
        Assert.Equal("a", row.Value);
        Assert.Equal(Guid.Empty, row.AltinnRowId);
    }

    /// <summary>
    /// The process has moved on with the sign, so a receipt that fails does not fail the request.
    /// </summary>
    [Fact]
    public async Task Next_SignAndSubmit_WhenTheReceiptFails_StillAnswersThatTheProcessMovedOn()
    {
        await using Fixture fixture = SignAndSubmitFixture(
            Ended,
            afterSubmit: (_, _) => throw new InvalidOperationException("The receipt could not be sent.")
        );

        ProcessChangeResult result = await fixture.ProcessEngine.Next(SignRequest(), CancellationToken.None);

        Assert.True(result.Success);
    }

    /// <summary>
    /// The chain can end the process and delete the data, so the receipt gets every signed form from memory, also one
    /// the cleanup left as it was.
    /// </summary>
    [Fact]
    public async Task Next_SignAndSubmit_HandsTheReceiptEverySignedFormFromMemory()
    {
        IReadOnlyDictionary<Guid, ReadOnlyMemory<byte>>? receiptContent = null;
        var action = new Mock<IUserAction>(MockBehavior.Strict);
        action.Setup(a => a.Id).Returns("sign");
        action
            .Setup(a => a.HandleAction(It.IsAny<UserActionContext>()))
            .ReturnsAsync(
                (UserActionContext context) =>
                {
                    context.SignAndSubmit?.Defer(
                        new SignatureContext(
                            new InstanceIdentifier(_instanceOwnerPartyId, _instanceGuid),
                            "Task_1",
                            "signatures",
                            new Signee { UserId = "1337", PersonNumber = "22927774937" },
                            new DataElementSignature(_formDataGuid.ToString())
                        ),
                        (content, _) =>
                        {
                            receiptContent = content;
                            return Task.CompletedTask;
                        }
                    );
                    return UserActionResult.SuccessResult();
                }
            );
        await using Fixture fixture = PrepareFixture([action.Object]);
        // A form without repeating-group rows, hidden data or shadow fields: the cleanup leaves it as it is.
        byte[] form = JsonSerializer.SerializeToUtf8Bytes(new RowsModel { Rows = [new Row { Value = "a" }] });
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
            .ReturnsAsync(form);

        ProcessChangeResult result = await fixture.ProcessEngine.Next(NextRequest(FormInstance(), "sign"));

        Assert.True(result.Success, result.ErrorMessage);
        Assert.NotNull(receiptContent);
        Assert.True(receiptContent[_formDataGuid].Span.SequenceEqual(form));
    }
}
