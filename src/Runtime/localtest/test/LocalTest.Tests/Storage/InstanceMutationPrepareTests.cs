using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Altinn.AccessManagement.Core.Models;
using Altinn.Platform.Storage.Authorization;
using Altinn.Platform.Storage.Configuration;
using Altinn.Platform.Storage.Controllers;
using Altinn.Platform.Storage.Helpers;
using Altinn.Platform.Storage.Interface.Enums;
using Altinn.Platform.Storage.Interface.Models;
using Altinn.Platform.Storage.Models;
using Altinn.Platform.Storage.Repository;
using Altinn.Platform.Storage.Services;
using AltinnCore.Authentication.Constants;
using LocalTest.Services.Storage.Implementation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Xunit;

namespace LocalTest.Tests.Storage;

/// <summary>
/// Storage's tests of prepared instance mutations (prepare, discard, and commit with <c>commitPrepared</c>), where they
/// apply to LocalTest's disk storage.
/// </summary>
public sealed class InstanceMutationPrepareTests
{
    private const string AppOwner = "ttd";
    private const string AppId = "ttd/localtest-content-etag-tests";
    private const string TaskId = "Task_1";
    private const string FormDataType = "model";
    private const string SignatureDataType = "signatures";
    private const int SignerUserId = 1337;
    private const string SignerUserIdText = "1337";
    private static readonly Guid _systemUserId = Guid.Parse("8d7e6f1c-2b3a-4c5d-9e8f-7a6b5c4d3e2f");

    public enum PrepareRefusal
    {
        WithoutInstanceVersion,
        AtAnOlderInstanceVersion,
        InstanceProcessing,
        WithNeitherWritesNorSign,
        SigneeWithoutUserIdOrSystemUserId,
        EmptySignatureDataType,
        WithoutDataElementSignatures,
        DataElementIdNotAGuid,
        WithProcessState,
        WithExpectedProcessStatus,
        WithCommitPrepared,
    }

    public enum UnsignableElement
    {
        Missing,
        DeletedByThePrepare,
        HardDeleted,
        TheSignDocumentTheSignReplaces,
    }

    public enum SigneeNotCaller
    {
        AnotherUser,
        UserNamingASystemUser,
        SystemUserNamingAUser,
        AnotherSystemUser,
        ServiceOwner,
    }

    public enum CommitWithMore
    {
        ProcessState,
        UpdateDataElements,
        DataValues,
        DeleteInstance,
        WithoutId,
    }

    [Fact]
    public async Task PrepareMutation_UpdateAndSign_AnswersTheInstanceAsTheCommitWouldLeaveItAndChangesNothing()
    {
        await using var storage = new LocalStorageFixture();
        Instance instance = await CreateInstanceInTask(storage);
        DataElement formData = await CreateFormData(storage, instance, "draft");
        DataElement attachment = await CreateFormData(storage, instance, "attachment");
        VisibleState before = await ReadVisibleState(storage, instance);
        DateTime prepareStarted = DateTime.UtcNow;

        InstanceMutationPrepareResponse response = await PrepareOk(
            storage,
            instance,
            UpdateAndSign(formData, attachment.Id),
            parts: ("form", "final")
        );

        Assert.InRange(response.Expires, prepareStarted.AddMinutes(2), DateTime.UtcNow.AddMinutes(2));
        Assert.Empty(response.CreatedDataElementIds);
        SignDocument signDocument = Assert.IsType<SignDocument>(response.SignDocument);
        Assert.Equal(
            new[] { Sha256("final"), Sha256("attachment") },
            signDocument.DataElementSignatures.Select(signature => signature.Sha256Hash)
        );
        Assert.Equal(SignerUserIdText, signDocument.SigneeInfo.UserId);
        Assert.Equal(InstanceGuid(instance).ToString(), signDocument.InstanceGuid);
        Instance preview = Assert.IsType<Instance>(response.Instance);
        DataElement previewFormData = preview.Data.Single(e => e.Id == formData.Id);
        Assert.NotEqual(formData.BlobVersionId, previewFormData.BlobVersionId);
        Assert.Equal(SignerUserIdText, previewFormData.LastChangedBy);
        Assert.Equal("final", await ReadBlob(storage, previewFormData.BlobStoragePath));
        DataElement previewSignDocument = Assert.Single(SignDocuments(preview));
        Assert.Equal(signDocument.Id, previewSignDocument.Id);
        Assert.Equal(SignerUserIdText, previewSignDocument.CreatedBy);
        Assert.True(previewSignDocument.Locked);
        Assert.Equal("application/json", previewSignDocument.ContentType);
        Assert.Equal($"{SignatureDataType}.json", previewSignDocument.Filename);
        Assert.Equal(TaskId, Assert.Single(previewSignDocument.References).Value);
        Assert.Equal(ProcessStatus.Idle, preview.Process.Status);
        Assert.Equal(before, await ReadVisibleState(storage, instance));
        Assert.Equal(1, CountPreparedMutations(storage));
    }

    [Fact]
    public async Task CommitMutation_CommitPrepared_AppliesTheWritesTheSignAndTheClaimTogether()
    {
        await using var storage = new LocalStorageFixture();
        Instance instance = await CreateInstanceInTask(storage);
        DataElement formData = await CreateFormData(storage, instance, "draft");
        InstanceMutationPrepareRequest request = UpdateAndSign(formData);
        request.CreateDataElements =
        [
            new InstanceMutationCreateDataElement { DataType = FormDataType, ContentPartName = "created" },
        ];
        InstanceVersionResult baseVersions = await ReadVersions(storage, instance);
        InstanceMutationPrepareResponse prepared = await PrepareOk(
            storage,
            instance,
            request,
            parts: [("form", "final"), ("created", "created")]
        );
        await Task.Delay(20);

        InstanceMutationResponse committed = await CommitPreparedOk(storage, instance, prepared.Id);

        Instance result = committed.Instance;
        Assert.False(committed.Replayed);
        Assert.Equal(ProcessStatus.Processing, result.Process.Status);
        Assert.Equal(TaskId, result.Process.CurrentTask.ElementId);
        Assert.Equal(
            new InstanceVersionResult(baseVersions.InstanceVersion + 1, baseVersions.ProcessStateVersion + 1),
            await ReadVersions(storage, instance)
        );
        Assert.Equal(prepared.CreatedDataElementIds, committed.CreatedDataElementIds);
        string createdId = Assert.Single(committed.CreatedDataElementIds);
        Assert.Equal("created", await ReadBlob(storage, result.Data.Single(e => e.Id == createdId).BlobStoragePath));
        Assert.Equal("final", await ReadBlob(storage, result.Data.Single(e => e.Id == formData.Id).BlobStoragePath));
        DataElement signDocumentElement = Assert.Single(SignDocuments(result));
        Assert.Equal(prepared.SignDocument?.Id, signDocumentElement.Id);
        Assert.Equal(SignerUserIdText, signDocumentElement.CreatedBy);
        SignDocument signDocument = await ReadSignDocument(storage, result);
        Assert.Equal(Sha256("final"), Assert.Single(signDocument.DataElementSignatures).Sha256Hash);
        Assert.Equal(SignerUserIdText, result.Data.Single(e => e.Id == formData.Id).LastChangedBy);
        Assert.Equal(0, CountPreparedMutations(storage));

        InstanceEvent signed = Assert.Single(await ReadEvents(storage, instance, InstanceEventType.Signed));
        Assert.Equal(SignerUserId, signed.User.UserId);
        Assert.Null(signed.User.OrgId);
        Assert.True(signed.Created < result.LastChanged);
        InstanceEvent saved = Assert.Single(
            await ReadEvents(storage, instance, InstanceEventType.Saved),
            e => e.DataId == formData.Id
        );
        Assert.Equal(SignerUserId, saved.User.UserId);
        Assert.DoesNotContain(
            await ReadEvents(storage, instance, InstanceEventType.Created),
            e => e.DataId == signDocumentElement.Id
        );
    }

    [Fact]
    public async Task CommitMutation_CommitPreparedDataWritesWithoutASign_AppliesTheWritesWithTheClaimAndSignsNothing()
    {
        await using var storage = new LocalStorageFixture();
        Instance instance = await CreateInstanceInTask(storage);
        DataElement formData = await CreateFormData(storage, instance, "draft");
        InstanceMutationPrepareRequest request = UpdateAndSign(formData);
        request.Sign = null;
        request.DataValues = new Dictionary<string, string?> { ["amount"] = "42" };
        VisibleState before = await ReadVisibleState(storage, instance);
        var policies = new Policies(signPermitted: false);

        InstanceMutationPrepareResponse prepared = await PrepareOk(
            storage,
            instance,
            request,
            policies: policies,
            parts: ("form", "final")
        );
        VisibleState afterPrepare = await ReadVisibleState(storage, instance);
        InstanceMutationResponse committed = await CommitPreparedOk(storage, instance, prepared.Id);

        Assert.Null(prepared.SignDocument);
        Instance preview = Assert.IsType<Instance>(prepared.Instance);
        Assert.Empty(SignDocuments(preview));
        Assert.Equal("42", preview.DataValues["amount"]);
        Assert.Equal("final", await ReadBlob(storage, preview.Data.Single(e => e.Id == formData.Id).BlobStoragePath));
        Assert.Equal(before, afterPrepare);

        Instance result = committed.Instance;
        Assert.Equal(ProcessStatus.Processing, result.Process.Status);
        Assert.Equal("42", result.DataValues["amount"]);
        Assert.Equal("final", await ReadBlob(storage, result.Data.Single(e => e.Id == formData.Id).BlobStoragePath));
        Assert.Empty(SignDocuments(result));
        Assert.Empty(await ReadEvents(storage, instance, InstanceEventType.Signed));
        Assert.Equal(0, policies.SignAsked);
    }

    [Fact]
    public async Task CommitMutation_CommitPreparedBySystemUser_AttributesTheSignToTheSystemUser()
    {
        await using var storage = new LocalStorageFixture();
        Instance instance = await CreateInstanceInTask(storage);
        DataElement formData = await CreateFormData(storage, instance, "stored");
        InstanceMutationPrepareResponse prepared = await PrepareOk(
            storage,
            instance,
            SignOnly(Sign(new Signee { SystemUserId = _systemUserId }, formData.Id)),
            SystemUser(_systemUserId, "910000001")
        );

        InstanceMutationResponse committed = await CommitPreparedOk(storage, instance, prepared.Id);

        PlatformUser user = Assert.Single(await ReadEvents(storage, instance, InstanceEventType.Signed)).User;
        Assert.Equal(_systemUserId, user.SystemUserId);
        Assert.Equal("910000001", user.SystemUserOwnerOrgNo);
        Assert.Null(user.UserId);
        Assert.Equal("910000001", Assert.Single(SignDocuments(committed.Instance)).CreatedBy);
    }

    [Fact]
    public async Task PrepareMutation_SignerSignedBefore_ReplacesOnlyThatSignersSignDocument()
    {
        await using var storage = new LocalStorageFixture();
        Instance instance = await CreateInstanceInTask(storage);
        DataElement formData = await CreateFormData(storage, instance, "stored");
        await CommitPreparedOk(
            storage,
            instance,
            (await PrepareOk(storage, instance, SignOnly(Sign(UserSignee(), formData.Id)))).Id
        );
        await ReleaseClaim(storage, instance);
        DataElement earlier = Assert.Single(SignDocuments(await ReadInstance(storage, instance)));
        await CommitPreparedOk(
            storage,
            instance,
            (
                await PrepareOk(
                    storage,
                    instance,
                    SignOnly(Sign(new Signee { SystemUserId = _systemUserId }, formData.Id)),
                    SystemUser(_systemUserId, "910000001")
                )
            ).Id
        );
        await ReleaseClaim(storage, instance);
        DataElement otherSigners = SignDocuments(await ReadInstance(storage, instance))
            .Single(e => e.Id != earlier.Id);

        InstanceMutationPrepareResponse prepared = await PrepareOk(
            storage,
            instance,
            SignOnly(Sign(UserSignee(), formData.Id))
        );

        Instance preview = Assert.IsType<Instance>(prepared.Instance);
        Assert.Equal(
            new[] { otherSigners.Id, prepared.SignDocument?.Id }.Order(),
            SignDocuments(preview).Select(e => e.Id).Order()
        );
        InstanceMutationResponse committed = await CommitPreparedOk(storage, instance, prepared.Id);
        Assert.DoesNotContain(SignDocuments(committed.Instance), e => e.Id == earlier.Id);
        Assert.Contains(SignDocuments(committed.Instance), e => e.Id == otherSigners.Id);
    }

    [Fact]
    public async Task PrepareMutation_CallerWithoutSign_ReturnsForbiddenAndStagesNothing()
    {
        await using var storage = new LocalStorageFixture();
        Instance instance = await CreateInstanceInTask(storage);
        DataElement formData = await CreateFormData(storage, instance, "stored");
        StagedState before = ReadStagedState(storage, instance);

        ActionResult<InstanceMutationPrepareResponse> result = await Prepare(
            storage,
            instance,
            UpdateAndSign(formData),
            EndUser(),
            policies: new Policies(signPermitted: false),
            parts: ("form", "final")
        );

        Assert.IsType<ForbidResult>(result.Result);
        Assert.Equal(before, ReadStagedState(storage, instance));
    }

    [Theory]
    [InlineData(SigneeNotCaller.AnotherUser)]
    [InlineData(SigneeNotCaller.UserNamingASystemUser)]
    [InlineData(SigneeNotCaller.SystemUserNamingAUser)]
    [InlineData(SigneeNotCaller.AnotherSystemUser)]
    [InlineData(SigneeNotCaller.ServiceOwner)]
    public async Task PrepareMutation_SigneeIsNotTheCaller_ReturnsForbiddenAndStagesNothing(
        SigneeNotCaller signeeNotCaller
    )
    {
        await using var storage = new LocalStorageFixture();
        Instance instance = await CreateInstanceInTask(storage);
        DataElement formData = await CreateFormData(storage, instance, "stored");
        StagedState before = ReadStagedState(storage, instance);
        (ClaimsPrincipal caller, Signee signee) = signeeNotCaller switch
        {
            SigneeNotCaller.AnotherUser => (EndUser(), new Signee { UserId = "1338" }),
            SigneeNotCaller.UserNamingASystemUser => (
                EndUser(),
                new Signee { UserId = SignerUserIdText, SystemUserId = _systemUserId }
            ),
            SigneeNotCaller.SystemUserNamingAUser => (SystemUser(_systemUserId, "910000001"), UserSignee()),
            SigneeNotCaller.AnotherSystemUser => (
                SystemUser(_systemUserId, "910000001"),
                new Signee { SystemUserId = Guid.NewGuid() }
            ),
            SigneeNotCaller.ServiceOwner => (App(), UserSignee()),
            _ => throw new ArgumentOutOfRangeException(nameof(signeeNotCaller)),
        };
        InstanceMutationPrepareRequest request = UpdateAndSign(formData);
        request.Sign = Sign(signee, formData.Id);
        var policies = new Policies();

        ActionResult<InstanceMutationPrepareResponse> result = await Prepare(
            storage,
            instance,
            request,
            caller,
            policies: policies,
            parts: ("form", "final")
        );

        Assert.Equal("signee_not_caller", AssertProblem(result.Result, StatusCodes.Status403Forbidden).Type);
        Assert.Equal(before, ReadStagedState(storage, instance));
        Assert.Equal(0, policies.SignAsked);
    }

    [Theory]
    [InlineData(PrepareRefusal.WithoutInstanceVersion, 400)]
    [InlineData(PrepareRefusal.AtAnOlderInstanceVersion, 412)]
    [InlineData(PrepareRefusal.InstanceProcessing, 409)]
    [InlineData(PrepareRefusal.WithNeitherWritesNorSign, 400)]
    [InlineData(PrepareRefusal.SigneeWithoutUserIdOrSystemUserId, 400)]
    [InlineData(PrepareRefusal.EmptySignatureDataType, 400)]
    [InlineData(PrepareRefusal.WithoutDataElementSignatures, 400)]
    [InlineData(PrepareRefusal.DataElementIdNotAGuid, 400)]
    [InlineData(PrepareRefusal.WithProcessState, 400)]
    [InlineData(PrepareRefusal.WithExpectedProcessStatus, 400)]
    [InlineData(PrepareRefusal.WithCommitPrepared, 400)]
    public async Task PrepareMutation_Refused_StagesNothing(PrepareRefusal refusal, int status)
    {
        await using var storage = new LocalStorageFixture();
        Instance instance = await CreateInstanceInTask(storage);
        DataElement formData = await CreateFormData(storage, instance, "stored");
        InstanceMutationPrepareRequest request = UpdateAndSign(formData);
        SignRequest sign = request.Sign ?? new SignRequest();
        int currentVersion = (await ReadVersions(storage, instance)).InstanceVersion;
        MutationHeaders? headers = null;
        (string Name, JToken Value)? extraMember = null;
        switch (refusal)
        {
            case PrepareRefusal.WithoutInstanceVersion:
                headers = new MutationHeaders();
                break;
            case PrepareRefusal.AtAnOlderInstanceVersion:
                headers = new MutationHeaders(currentVersion - 1);
                break;
            case PrepareRefusal.InstanceProcessing:
                await SetProcessStatus(storage, instance, ProcessStatus.Processing);
                break;
            case PrepareRefusal.WithNeitherWritesNorSign:
                request = new InstanceMutationPrepareRequest();
                break;
            case PrepareRefusal.SigneeWithoutUserIdOrSystemUserId:
                sign.Signee = new Signee();
                break;
            case PrepareRefusal.EmptySignatureDataType:
                sign.SignatureDocumentDataType = "";
                break;
            case PrepareRefusal.WithoutDataElementSignatures:
                sign.DataElementSignatures = null;
                break;
            case PrepareRefusal.DataElementIdNotAGuid:
                sign.DataElementSignatures = [new SignRequest.DataElementSignature { DataElementId = "not-a-guid" }];
                break;
            case PrepareRefusal.WithProcessState:
                extraMember = ("processState", JObject.FromObject(new { state = new { } }));
                break;
            case PrepareRefusal.WithExpectedProcessStatus:
                extraMember = ("expectedProcessStatus", "idle");
                break;
            case PrepareRefusal.WithCommitPrepared:
                extraMember = ("commitPrepared", JObject.FromObject(new { id = Guid.NewGuid() }));
                break;
        }

        StagedState before = ReadStagedState(storage, instance);

        ActionResult<InstanceMutationPrepareResponse> result = await Prepare(
            storage,
            instance,
            request,
            EndUser(),
            headers,
            extraMember: extraMember,
            parts: request.UpdateDataElements?.Count > 0 ? [("form", "final")] : []
        );

        Assert.Equal(status, StatusCode(result.Result));
        Assert.Equal(before, ReadStagedState(storage, instance));
    }

    /// <summary>
    /// The app sends the members of Storage's newer models, such as an update's deleteStatus, which the
    /// Storage.Interface package LocalTest uses does not have. Only the prepare's own unknown members are refused.
    /// </summary>
    [Fact]
    public async Task PrepareMutation_UpdateWithAMemberOfStoragesNewerModels_IsPrepared()
    {
        await using var storage = new LocalStorageFixture();
        Instance instance = await CreateInstanceInTask(storage);
        DataElement formData = await CreateFormData(storage, instance, "draft");

        ActionResult<InstanceMutationPrepareResponse> result = await Prepare(
            storage,
            instance,
            UpdateAndSign(formData),
            EndUser(),
            editJson: json =>
                (
                    json.SelectToken("updateDataElements[0]") as JObject
                    ?? throw new InvalidOperationException("The prepare has no update.")
                )["deleteStatus"] = null,
            parts: ("form", "final")
        );

        Assert.IsType<CreatedResult>(result.Result);
    }

    [Theory]
    [InlineData(UnsignableElement.Missing)]
    [InlineData(UnsignableElement.DeletedByThePrepare)]
    [InlineData(UnsignableElement.HardDeleted)]
    [InlineData(UnsignableElement.TheSignDocumentTheSignReplaces)]
    public async Task PrepareMutation_SignsAnElementTheInstanceWontHave_ReturnsBadRequestAndStagesNothing(
        UnsignableElement unsignable
    )
    {
        await using var storage = new LocalStorageFixture();
        Instance instance = await CreateInstanceInTask(storage);
        DataElement formData = await CreateFormData(storage, instance, "stored");
        InstanceMutationPrepareRequest request = SignOnly(Sign(UserSignee(), formData.Id));
        switch (unsignable)
        {
            case UnsignableElement.Missing:
                request.Sign = Sign(UserSignee(), formData.Id, Guid.NewGuid().ToString());
                break;
            case UnsignableElement.DeletedByThePrepare:
                request.DeleteDataElements = [new InstanceMutationDeleteDataElement { DataElementId = Guid.Parse(formData.Id) }];
                break;
            case UnsignableElement.HardDeleted:
                await HardDelete(storage, instance, formData);
                break;
            case UnsignableElement.TheSignDocumentTheSignReplaces:
                await CommitPreparedOk(
                    storage,
                    instance,
                    (await PrepareOk(storage, instance, SignOnly(Sign(UserSignee(), formData.Id)))).Id
                );
                await ReleaseClaim(storage, instance);
                DataElement earlier = Assert.Single(SignDocuments(await ReadInstance(storage, instance)));
                request.Sign = Sign(UserSignee(), formData.Id, earlier.Id);
                break;
        }

        StagedState before = ReadStagedState(storage, instance);

        ActionResult<InstanceMutationPrepareResponse> result = await Prepare(storage, instance, request, EndUser());

        Assert.Equal(StatusCodes.Status400BadRequest, StatusCode(result.Result));
        Assert.Equal(before, ReadStagedState(storage, instance));
    }

    [Fact]
    public async Task PrepareMutation_SignatureDataTypeBoundToAnotherTask_ReturnsTaskBindingConflictAndStagesNothing()
    {
        await using var storage = new LocalStorageFixture();
        Instance instance = await CreateInstanceInTask(storage, "Task_2");
        DataElement formData = await CreateFormData(storage, instance, "stored");
        StagedState before = ReadStagedState(storage, instance);

        ActionResult<InstanceMutationPrepareResponse> result = await Prepare(
            storage,
            instance,
            SignOnly(Sign(UserSignee(), formData.Id)),
            EndUser()
        );

        Assert.Equal(StatusCodes.Status409Conflict, StatusCode(result.Result));
        Assert.Equal(before, ReadStagedState(storage, instance));
    }

    [Fact]
    public async Task DiscardPreparedMutation_ByThePreparer_DiscardsItOnceAndForAll()
    {
        await using var storage = new LocalStorageFixture();
        Instance instance = await CreateInstanceInTask(storage);
        DataElement formData = await CreateFormData(storage, instance, "stored");
        InstanceMutationPrepareResponse prepared = await PrepareOk(
            storage,
            instance,
            SignOnly(Sign(UserSignee(), formData.Id))
        );
        VisibleState before = await ReadVisibleState(storage, instance);

        Assert.IsType<NoContentResult>(await Discard(storage, instance, prepared.Id, EndUser()));
        Assert.IsType<NoContentResult>(await Discard(storage, instance, prepared.Id, EndUser()));

        Assert.Equal(0, CountPreparedMutations(storage));
        ActionResult<InstanceMutationResponse> commit = await CommitPrepared(storage, instance, prepared.Id);
        Assert.Equal("prepared_mutation_not_found", AssertProblem(commit.Result, StatusCodes.Status404NotFound).Type);
        Assert.Equal(before, await ReadVisibleState(storage, instance));
    }

    [Fact]
    public async Task DiscardPreparedMutation_ByTheApp_DiscardsIt()
    {
        await using var storage = new LocalStorageFixture();
        Instance instance = await CreateInstanceInTask(storage);
        DataElement formData = await CreateFormData(storage, instance, "stored");
        InstanceMutationPrepareResponse prepared = await PrepareOk(
            storage,
            instance,
            SignOnly(Sign(UserSignee(), formData.Id))
        );

        Assert.IsType<NoContentResult>(await Discard(storage, instance, prepared.Id, App()));

        Assert.Equal(0, CountPreparedMutations(storage));
    }

    [Fact]
    public async Task DiscardPreparedMutation_BySomeoneElse_ReturnsForbiddenAndKeepsIt()
    {
        await using var storage = new LocalStorageFixture();
        Instance instance = await CreateInstanceInTask(storage);
        DataElement formData = await CreateFormData(storage, instance, "stored");
        InstanceMutationPrepareResponse prepared = await PrepareOk(
            storage,
            instance,
            SignOnly(Sign(UserSignee(), formData.Id))
        );

        Assert.IsType<ForbidResult>(
            await Discard(storage, instance, prepared.Id, SystemUser(_systemUserId, "910000001"))
        );

        Assert.Equal(1, CountPreparedMutations(storage));
    }

    [Fact]
    public async Task DiscardPreparedMutation_Unknown_ReturnsNoContent()
    {
        await using var storage = new LocalStorageFixture();
        Instance instance = await CreateInstanceInTask(storage);

        Assert.IsType<NoContentResult>(await Discard(storage, instance, Guid.NewGuid(), EndUser()));
    }

    [Fact]
    public async Task CommitMutation_CommitPreparedByAnyoneButTheApp_ReturnsForbiddenAndChangesNothing()
    {
        await using var storage = new LocalStorageFixture();
        Instance instance = await CreateInstanceInTask(storage);
        DataElement formData = await CreateFormData(storage, instance, "stored");
        InstanceMutationPrepareResponse prepared = await PrepareOk(
            storage,
            instance,
            SignOnly(Sign(UserSignee(), formData.Id))
        );
        VisibleState before = await ReadVisibleState(storage, instance);

        ActionResult<InstanceMutationResponse> result = await CommitPrepared(
            storage,
            instance,
            prepared.Id,
            caller: EndUser()
        );

        Assert.IsType<ForbidResult>(result.Result);
        Assert.Equal(before, await ReadVisibleState(storage, instance));
        Assert.Equal(1, CountPreparedMutations(storage));
    }

    [Fact]
    public async Task CommitMutation_InstanceChangedAfterThePrepare_ReturnsPreconditionFailedAndChangesNothing()
    {
        await using var storage = new LocalStorageFixture();
        Instance instance = await CreateInstanceInTask(storage);
        DataElement formData = await CreateFormData(storage, instance, "stored");
        InstanceMutationPrepareResponse prepared = await PrepareOk(
            storage,
            instance,
            SignOnly(Sign(UserSignee(), formData.Id))
        );
        int baseVersion = (await ReadVersions(storage, instance)).InstanceVersion;
        await CreateFormData(storage, instance, "written after the prepare");
        VisibleState before = await ReadVisibleState(storage, instance);

        ActionResult<InstanceMutationResponse> result = await CommitPrepared(
            storage,
            instance,
            prepared.Id,
            headers: new MutationHeaders(baseVersion)
        );

        Assert.Equal(StatusCodes.Status412PreconditionFailed, StatusCode(result.Result));
        Assert.Equal(before, await ReadVisibleState(storage, instance));
    }

    [Fact]
    public async Task CommitMutation_CommitPreparedUnknown_ReturnsNotFound()
    {
        await using var storage = new LocalStorageFixture();
        Instance instance = await CreateInstanceInTask(storage);

        ActionResult<InstanceMutationResponse> result = await CommitPrepared(storage, instance, Guid.NewGuid());

        Assert.Equal("prepared_mutation_not_found", AssertProblem(result.Result, StatusCodes.Status404NotFound).Type);
    }

    [Fact]
    public async Task CommitMutation_CommitPreparedExpired_ReturnsGoneAndChangesNothing()
    {
        await using var storage = new LocalStorageFixture();
        Instance instance = await CreateInstanceInTask(storage);
        DataElement formData = await CreateFormData(storage, instance, "stored");
        InstanceMutationPrepareResponse prepared = await PrepareOk(
            storage,
            instance,
            SignOnly(Sign(UserSignee(), formData.Id))
        );
        EditStoredPrepared(
            storage,
            prepared.Id,
            stored =>
                (
                    stored["Prepared"] as JObject ?? throw new InvalidOperationException("No prepared mutation.")
                )["Expires"] = DateTime.UtcNow.AddSeconds(-1)
        );
        VisibleState before = await ReadVisibleState(storage, instance);

        ActionResult<InstanceMutationResponse> result = await CommitPrepared(storage, instance, prepared.Id);

        Assert.Equal("prepared_mutation_expired", AssertProblem(result.Result, StatusCodes.Status410Gone).Type);
        Assert.Equal(before, await ReadVisibleState(storage, instance));
    }

    [Fact]
    public async Task CommitMutation_CommitPreparedStoredInAnotherPlanFormat_ReturnsNotFoundAndChangesNothing()
    {
        await using var storage = new LocalStorageFixture();
        Instance instance = await CreateInstanceInTask(storage);
        DataElement formData = await CreateFormData(storage, instance, "stored");
        InstanceMutationPrepareResponse prepared = await PrepareOk(
            storage,
            instance,
            SignOnly(Sign(UserSignee(), formData.Id))
        );
        EditStoredPrepared(storage, prepared.Id, stored => stored["Format"] = 0);
        VisibleState before = await ReadVisibleState(storage, instance);

        ActionResult<InstanceMutationResponse> result = await CommitPrepared(storage, instance, prepared.Id);

        Assert.Equal("prepared_mutation_not_found", AssertProblem(result.Result, StatusCodes.Status404NotFound).Type);
        Assert.Equal(before, await ReadVisibleState(storage, instance));
    }

    [Fact]
    public async Task CommitMutation_CommitPreparedReplayed_ReturnsTheCommittedResultWithoutCommittingAgain()
    {
        await using var storage = new LocalStorageFixture();
        Instance instance = await CreateInstanceInTask(storage);
        DataElement formData = await CreateFormData(storage, instance, "draft");
        InstanceMutationPrepareResponse prepared = await PrepareOk(
            storage,
            instance,
            UpdateAndSign(formData),
            parts: ("form", "final")
        );
        MutationHeaders headers = new((await ReadVersions(storage, instance)).InstanceVersion, Guid.NewGuid());
        InstanceMutationResponse first = await CommitPreparedOk(storage, instance, prepared.Id, headers);
        VisibleState afterFirst = await ReadVisibleState(storage, instance);

        InstanceMutationResponse replay = await CommitPreparedOk(storage, instance, prepared.Id, headers);

        Assert.True(replay.Replayed);
        Assert.Equal(first.CreatedDataElementIds, replay.CreatedDataElementIds);
        Assert.Equal(
            Assert.Single(SignDocuments(first.Instance)).Id,
            Assert.Single(SignDocuments(replay.Instance)).Id
        );
        Assert.Single(await ReadEvents(storage, instance, InstanceEventType.Signed));
        Assert.Equal(afterFirst, await ReadVisibleState(storage, instance));
    }

    [Theory]
    [InlineData(CommitWithMore.ProcessState)]
    [InlineData(CommitWithMore.UpdateDataElements)]
    [InlineData(CommitWithMore.DataValues)]
    [InlineData(CommitWithMore.DeleteInstance)]
    [InlineData(CommitWithMore.WithoutId)]
    public async Task CommitMutation_CommitPreparedWithMoreThanTheClaim_ReturnsBadRequestAndChangesNothing(
        CommitWithMore more
    )
    {
        await using var storage = new LocalStorageFixture();
        Instance instance = await CreateInstanceInTask(storage);
        DataElement formData = await CreateFormData(storage, instance, "stored");
        InstanceMutationPrepareResponse prepared = await PrepareOk(
            storage,
            instance,
            SignOnly(Sign(UserSignee(), formData.Id))
        );
        InstanceMutationRequestWithCommitPrepared request = CommitPreparedRequest(prepared.Id);
        switch (more)
        {
            case CommitWithMore.ProcessState:
                request.ProcessState = new ProcessStateUpdate { State = instance.Process };
                break;
            case CommitWithMore.UpdateDataElements:
                request.UpdateDataElements =
                [
                    new InstanceMutationUpdateDataElement { DataElementId = Guid.Parse(formData.Id), Filename = "x" },
                ];
                break;
            case CommitWithMore.DataValues:
                request.DataValues = new Dictionary<string, string?> { ["amount"] = "42" };
                break;
            case CommitWithMore.DeleteInstance:
                request.DeleteInstance = new InstanceMutationDeleteInstance { Hard = true };
                break;
            case CommitWithMore.WithoutId:
                request.CommitPrepared = new InstanceMutationCommitPrepared();
                break;
        }

        VisibleState before = await ReadVisibleState(storage, instance);

        ActionResult<InstanceMutationResponse> result = await Commit(storage, instance, request, App());

        Assert.Equal(StatusCodes.Status400BadRequest, StatusCode(result.Result));
        Assert.Equal(before, await ReadVisibleState(storage, instance));
    }

    [Fact]
    public async Task CommitMutation_CommitPreparedWithAnotherExpectedStatus_ReturnsConflictAndChangesNothing()
    {
        await using var storage = new LocalStorageFixture();
        Instance instance = await CreateInstanceInTask(storage);
        DataElement formData = await CreateFormData(storage, instance, "stored");
        InstanceMutationPrepareResponse prepared = await PrepareOk(
            storage,
            instance,
            SignOnly(Sign(UserSignee(), formData.Id))
        );
        InstanceMutationRequestWithCommitPrepared request = CommitPreparedRequest(prepared.Id);
        request.ExpectedProcessStatus = ProcessStatus.Processing;
        VisibleState before = await ReadVisibleState(storage, instance);

        ActionResult<InstanceMutationResponse> result = await Commit(storage, instance, request, App());

        Assert.Equal("process_status_conflict", AssertProblem(result.Result, StatusCodes.Status409Conflict).Type);
        Assert.Equal(before, await ReadVisibleState(storage, instance));
    }

    [Fact]
    public async Task CommitMutation_CommitPreparedWithoutAClaim_KeepsTheProcess()
    {
        await using var storage = new LocalStorageFixture();
        Instance instance = await CreateInstanceInTask(storage);
        DataElement formData = await CreateFormData(storage, instance, "stored");
        InstanceVersionResult baseVersions = await ReadVersions(storage, instance);
        InstanceMutationPrepareResponse prepared = await PrepareOk(
            storage,
            instance,
            SignOnly(Sign(UserSignee(), formData.Id))
        );
        InstanceMutationRequestWithCommitPrepared request = CommitPreparedRequest(prepared.Id);
        request.CommitPrepared = new InstanceMutationCommitPrepared { Id = prepared.Id };

        ActionResult<InstanceMutationResponse> result = await Commit(storage, instance, request, App());

        Instance committed = Assert.IsType<InstanceMutationResponse>(Assert.IsType<OkObjectResult>(result.Result).Value).Instance;
        Assert.Equal(ProcessStatus.Idle, committed.Process.Status);
        Assert.Single(SignDocuments(committed));
        Assert.Equal(
            new InstanceVersionResult(baseVersions.InstanceVersion + 1, baseVersions.ProcessStateVersion),
            await ReadVersions(storage, instance)
        );
    }

    private static InstanceMutationPrepareRequest UpdateAndSign(DataElement formData, params string[] alsoSigned) =>
        new()
        {
            UpdateDataElements =
            [
                new InstanceMutationUpdateDataElement { DataElementId = Guid.Parse(formData.Id), ContentPartName = "form" },
            ],
            Sign = Sign(UserSignee(), [formData.Id, .. alsoSigned]),
        };

    private static InstanceMutationPrepareRequest SignOnly(SignRequest sign) => new() { Sign = sign };

    private static Signee UserSignee() => new() { UserId = SignerUserIdText };

    private static SignRequest Sign(Signee signee, params string[] dataElementIds) =>
        new()
        {
            Signee = signee,
            SignatureDocumentDataType = SignatureDataType,
            GeneratedFromTask = TaskId,
            DataElementSignatures =
            [
                .. dataElementIds.Select(id => new SignRequest.DataElementSignature { DataElementId = id, Signed = true }),
            ],
        };

    private static InstanceMutationRequestWithCommitPrepared CommitPreparedRequest(Guid preparedMutationId) =>
        new()
        {
            ExpectedProcessStatus = ProcessStatus.Idle,
            CommitPrepared = new InstanceMutationCommitPrepared
            {
                Id = preparedMutationId,
                ProcessStatus = ProcessStatus.Processing,
            },
        };

    private static List<DataElement> SignDocuments(Instance instance) =>
        [.. instance.Data.Where(e => e.DataType == SignatureDataType)];

    private static string Sha256(string content) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(content)));

    private static int? StatusCode(IActionResult? result) =>
        result switch
        {
            JsonResult json => json.StatusCode,
            ObjectResult objectResult => objectResult.StatusCode,
            StatusCodeResult statusCodeResult => statusCodeResult.StatusCode,
            _ => null,
        };

    private static ProblemDetails AssertProblem(IActionResult? result, int statusCode)
    {
        Assert.Equal(statusCode, StatusCode(result));
        object? value = result switch
        {
            JsonResult json => json.Value,
            ObjectResult objectResult => objectResult.Value,
            _ => null,
        };
        return Assert.IsAssignableFrom<ProblemDetails>(value);
    }

    private static ClaimsPrincipal App() =>
        new(
            new ClaimsIdentity(
                [
                    new Claim(AltinnCoreClaimTypes.Org, AppOwner),
                    new Claim(AltinnCoreClaimTypes.OrgNumber, "991825827"),
                    new Claim(AltinnCoreClaimTypes.AuthenticationLevel, "3"),
                ],
                "test"
            )
        );

    private static ClaimsPrincipal EndUser() =>
        new(
            new ClaimsIdentity(
                [
                    new Claim(AltinnCoreClaimTypes.UserId, SignerUserIdText),
                    new Claim(AltinnCoreClaimTypes.AuthenticationLevel, "2"),
                ],
                "test"
            )
        );

    private static ClaimsPrincipal SystemUser(Guid systemUserId, string ownerOrgNumber) =>
        new(
            new ClaimsIdentity(
                [
                    new Claim(
                        "authorization_details",
                        System.Text.Json.JsonSerializer.Serialize(
                            new SystemUserClaim
                            {
                                Systemuser_id = [systemUserId.ToString()],
                                Systemuser_org = new OrgClaim { ID = $"0192:{ownerOrgNumber}" },
                                System_id = "the_matrix",
                            }
                        )
                    ),
                    new Claim(AltinnCoreClaimTypes.AuthenticationLevel, "3"),
                ],
                "mock-system-user"
            )
        );

    private static async Task<SignDocument> ReadSignDocument(LocalStorageFixture storage, Instance instance)
    {
        SignDocument? signDocument = JsonConvert.DeserializeObject<SignDocument>(
            await ReadBlob(storage, Assert.Single(SignDocuments(instance)).BlobStoragePath) ?? ""
        );
        Assert.NotNull(signDocument);
        return signDocument;
    }

    private static async Task<string?> ReadBlob(LocalStorageFixture storage, string blobStoragePath)
    {
        await using Stream? stream = await new BlobRepository(Options.Create(storage.Settings)).ReadBlob(
            AppOwner,
            blobStoragePath,
            null
        );
        if (stream is null)
        {
            return null;
        }

        using var reader = new StreamReader(stream);
        return await reader.ReadToEndAsync();
    }

    private static Task<List<InstanceEvent>> ReadEvents(
        LocalStorageFixture storage,
        Instance instance,
        InstanceEventType eventType
    ) => storage.InstanceEventRepository.ListInstanceEvents(instance.Id, [eventType.ToString()], null, null);

    private static Task<InstanceVersionResult> ReadVersions(LocalStorageFixture storage, Instance instance) =>
        storage.InstanceRepository.ReadVersions(InstanceGuid(instance));

    private static async Task<Instance> ReadInstance(LocalStorageFixture storage, Instance instance) =>
        (await storage.InstanceRepository.GetOne(InstanceGuid(instance), true, CancellationToken.None)).Instance;

    private static Task<DataElement> HardDelete(LocalStorageFixture storage, Instance instance, DataElement dataElement) =>
        storage.DataRepository.UpdateWithoutVersionBump(
            InstanceGuid(instance),
            Guid.Parse(dataElement.Id),
            new Dictionary<string, object>
            {
                ["/deleteStatus"] = new DeleteStatus
                {
                    IsHardDeleted = true,
                    HardDeleted = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                },
            },
            new DataElementUpdateContext()
        );

    private static async Task SetProcessStatus(LocalStorageFixture storage, Instance instance, ProcessStatus status)
    {
        Instance current = await ReadInstance(storage, instance);
        current.Process.Status = status;
        await storage.InstanceRepository.Update(current, [nameof(Instance.Process)], CancellationToken.None);
    }

    // The workflow releases its claim in its last save; the tests that commit more than once release it the same way.
    private static async Task ReleaseClaim(LocalStorageFixture storage, Instance instance)
    {
        ProcessState released = (await ReadInstance(storage, instance)).Process;
        released.Status = ProcessStatus.Idle;
        ActionResult<InstanceMutationResponse> result = await Commit(
            storage,
            instance,
            new InstanceMutationRequestWithCommitPrepared
            {
                ExpectedProcessStatus = ProcessStatus.Processing,
                ProcessState = new ProcessStateUpdate { State = released },
            },
            App()
        );
        Assert.IsType<OkObjectResult>(result.Result);
    }

    private static int CountPreparedMutations(LocalStorageFixture storage)
    {
        string folder = PreparedFolder(storage);
        return Directory.Exists(folder) ? Directory.GetFiles(folder, "*.json").Length : 0;
    }

    private static string PreparedFolder(LocalStorageFixture storage) =>
        Path.Combine(storage.Settings.LocalTestingStorageBasePath + storage.Settings.DocumentDbFolder, ".preparedmutations");

    private static void EditStoredPrepared(LocalStorageFixture storage, Guid preparedMutationId, Action<JObject> edit)
    {
        string path = Path.Combine(PreparedFolder(storage), $"{preparedMutationId}.json");
        JObject stored = JObject.Parse(File.ReadAllText(path));
        edit(stored);
        File.WriteAllText(path, stored.ToString());
    }

    private static async Task<VisibleState> ReadVisibleState(LocalStorageFixture storage, Instance instance)
    {
        Guid instanceGuid = InstanceGuid(instance);
        Instance current = await ReadInstance(storage, instance);
        Dictionary<string, string?> blobs = [];
        foreach (DataElement dataElement in await storage.DataRepository.ReadAll(instanceGuid))
        {
            blobs[dataElement.Id] = await ReadBlob(storage, dataElement.BlobStoragePath);
        }

        return new VisibleState(
            await storage.InstanceRepository.ReadVersions(instanceGuid),
            current.Process?.Status,
            JsonConvert.SerializeObject(current.DataValues),
            string.Join(
                ";",
                blobs.OrderBy(blob => blob.Key, StringComparer.Ordinal).Select(blob => $"{blob.Key}={blob.Value}")
            ),
            (await storage.InstanceEventRepository.ListInstanceEvents(instance.Id, null, null, null)).Count
        );
    }

    private static StagedState ReadStagedState(LocalStorageFixture storage, Instance instance)
    {
        string blobFolder = Path.Combine(
            storage.Settings.LocalTestingStorageBasePath + storage.Settings.BlobStorageFolder,
            AppId,
            InstanceGuid(instance).ToString()
        );
        List<string> blobNames = Directory.Exists(blobFolder)
            ?
            [
                .. Directory
                    .EnumerateFiles(blobFolder, "*", SearchOption.AllDirectories)
                    .Select(path => Path.GetRelativePath(blobFolder, path)),
            ]
            : [];
        blobNames.Sort(StringComparer.Ordinal);
        return new StagedState(string.Join(";", blobNames), CountPreparedMutations(storage));
    }

    private static async Task<DataElement> CreateFormData(LocalStorageFixture storage, Instance instance, string content)
    {
        ActionResult<InstanceMutationResponse> result = await Commit(
            storage,
            instance,
            new InstanceMutationRequestWithCommitPrepared
            {
                CreateDataElements =
                [
                    new InstanceMutationCreateDataElement { DataType = FormDataType, ContentPartName = "created" },
                ],
            },
            App(),
            contentParts: ("created", content)
        );
        InstanceMutationResponse response = Assert.IsType<InstanceMutationResponse>(
            Assert.IsType<OkObjectResult>(result.Result).Value
        );
        string createdId = Assert.Single(response.CreatedDataElementIds);
        return response.Instance.Data.Single(dataElement => dataElement.Id == createdId);
    }

    private static async Task<Instance> CreateInstanceInTask(LocalStorageFixture storage, string taskId = TaskId)
    {
        Instance instance = await storage.CreateInstance();
        instance.Process = new ProcessState
        {
            Started = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            Status = ProcessStatus.Idle,
            CurrentTask = new ProcessElementInfo
            {
                ElementId = taskId,
                AltinnTaskType = "signing",
                Flow = 2,
            },
        };
        return await storage.InstanceRepository.Update(instance, [nameof(Instance.Process)], CancellationToken.None);
    }

    private static Guid InstanceGuid(Instance instance) => Guid.Parse(instance.Id.Split('/')[1]);

    private static async Task<InstanceMutationPrepareResponse> PrepareOk(
        LocalStorageFixture storage,
        Instance instance,
        InstanceMutationPrepareRequest request,
        ClaimsPrincipal? caller = null,
        Policies? policies = null,
        params (string PartName, string Content)[] parts
    )
    {
        ActionResult<InstanceMutationPrepareResponse> result = await Prepare(
            storage,
            instance,
            request,
            caller ?? EndUser(),
            policies: policies,
            parts: parts
        );
        return Assert.IsType<InstanceMutationPrepareResponse>(Assert.IsType<CreatedResult>(result.Result).Value);
    }

    private static async Task<ActionResult<InstanceMutationPrepareResponse>> Prepare(
        LocalStorageFixture storage,
        Instance instance,
        InstanceMutationPrepareRequest request,
        ClaimsPrincipal caller,
        MutationHeaders? headers = null,
        Policies? policies = null,
        (string Name, JToken Value)? extraMember = null,
        Action<JObject>? editJson = null,
        params (string PartName, string Content)[] parts
    )
    {
        headers ??= new MutationHeaders((await ReadVersions(storage, instance)).InstanceVersion);
        JObject json = JObject.FromObject(request);
        if (extraMember is { } member)
        {
            json[member.Name] = member.Value;
        }

        editJson?.Invoke(json);

        HttpContext httpContext = await CreateHttpContext(caller, json.ToString(), headers, parts);
        return await CreateController(storage, httpContext, policies ?? new Policies())
            .PrepareMutation(
                int.Parse(instance.InstanceOwner.PartyId, CultureInfo.InvariantCulture),
                InstanceGuid(instance),
                CancellationToken.None
            );
    }

    private static async Task<IActionResult> Discard(
        LocalStorageFixture storage,
        Instance instance,
        Guid preparedMutationId,
        ClaimsPrincipal caller
    )
    {
        HttpContext httpContext = new DefaultHttpContext { User = caller };
        return await CreateController(storage, httpContext, new Policies())
            .DiscardPreparedMutation(
                int.Parse(instance.InstanceOwner.PartyId, CultureInfo.InvariantCulture),
                InstanceGuid(instance),
                preparedMutationId,
                CancellationToken.None
            );
    }

    private static async Task<InstanceMutationResponse> CommitPreparedOk(
        LocalStorageFixture storage,
        Instance instance,
        Guid preparedMutationId,
        MutationHeaders? headers = null
    )
    {
        ActionResult<InstanceMutationResponse> result = await CommitPrepared(
            storage,
            instance,
            preparedMutationId,
            headers: headers
        );
        return Assert.IsType<InstanceMutationResponse>(Assert.IsType<OkObjectResult>(result.Result).Value);
    }

    private static Task<ActionResult<InstanceMutationResponse>> CommitPrepared(
        LocalStorageFixture storage,
        Instance instance,
        Guid preparedMutationId,
        ClaimsPrincipal? caller = null,
        MutationHeaders? headers = null
    ) => Commit(storage, instance, CommitPreparedRequest(preparedMutationId), caller ?? App(), headers);

    private static async Task<ActionResult<InstanceMutationResponse>> Commit(
        LocalStorageFixture storage,
        Instance instance,
        InstanceMutationRequestWithCommitPrepared request,
        ClaimsPrincipal caller,
        MutationHeaders? headers = null,
        params (string PartName, string Content)[] contentParts
    )
    {
        HttpContext httpContext = await CreateHttpContext(
            caller,
            JsonConvert.SerializeObject(request),
            headers ?? new MutationHeaders(),
            contentParts
        );
        return await CreateController(storage, httpContext, new Policies())
            .CommitMutation(
                int.Parse(instance.InstanceOwner.PartyId, CultureInfo.InvariantCulture),
                InstanceGuid(instance),
                CancellationToken.None
            );
    }

    private static async Task<HttpContext> CreateHttpContext(
        ClaimsPrincipal caller,
        string mutationJson,
        MutationHeaders headers,
        (string PartName, string Content)[] parts
    )
    {
        var httpContext = new DefaultHttpContext { User = caller };
        if (parts.Length == 0)
        {
            httpContext.Request.ContentType = "application/json";
            httpContext.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(mutationJson));
        }
        else
        {
            using var content = new MultipartFormDataContent();
            content.Add(new StringContent(mutationJson, Encoding.UTF8, "application/json"), "mutation");
            foreach ((string partName, string partContent) in parts)
            {
                content.Add(new StringContent(partContent, Encoding.UTF8, "text/plain"), partName, "file.txt");
            }

            var body = new MemoryStream();
            await content.CopyToAsync(body);
            body.Position = 0;
            httpContext.Request.ContentType = content.Headers.ContentType?.ToString();
            httpContext.Request.Body = body;
        }

        if (headers.InstanceVersion is { } instanceVersion)
        {
            httpContext.Request.Headers[StorageHeaders.IfInstanceVersionMatch] = instanceVersion.ToString(
                CultureInfo.InvariantCulture
            );
        }

        if (headers.IdempotencyKey is { } idempotencyKey)
        {
            httpContext.Request.Headers[StorageHeaders.IdempotencyKey] = idempotencyKey.ToString();
        }

        return httpContext;
    }

    private static InstanceMutationsController CreateController(
        LocalStorageFixture storage,
        HttpContext httpContext,
        Policies policies
    )
    {
        IOptions<GeneralSettings> settings = Options.Create(new GeneralSettings { Hostname = "localhost" });
        var blobRepository = new BlobRepository(Options.Create(storage.Settings));
        IApplicationRepository applicationRepository = ApplicationRepository();
        var instanceEventService = new InstanceEventService(
            storage.InstanceEventRepository,
            new HttpContextAccessor { HttpContext = httpContext }
        );
        var dataService = new DataService(
            storage.DataRepository,
            blobRepository,
            instanceEventService,
            storage.MutationRepository,
            storage.InstanceRepository
        );
        var authorization = new Mock<IAuthorization>();
        authorization
            .Setup(a =>
                a.AuthorizeInstanceAction(
                    It.IsAny<Instance>(),
                    It.IsAny<string>(),
                    It.IsAny<string?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(true);
        authorization
            .Setup(a =>
                a.AuthorizeAnyOfInstanceActions(
                    It.IsAny<Instance>(),
                    It.IsAny<List<string>>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(true);

        return new InstanceMutationsController(
            storage.DataRepository,
            blobRepository,
            storage.InstanceRepository,
            storage.MutationRepository,
            applicationRepository,
            dataService,
            instanceEventService,
            settings,
            authorization.Object,
            policies.Service,
            new ProcessAuthorizer(
                authorization.Object,
                Mock.Of<IClaimsPrincipalProvider>(provider => provider.GetUser() == httpContext.User),
                settings
            ),
            new SigningService(
                storage.InstanceRepository,
                dataService,
                storage.DataRepository,
                new ApplicationService(applicationRepository),
                instanceEventService,
                storage.MutationRepository,
                applicationRepository,
                blobRepository,
                NullLogger<SigningService>.Instance
            )
        )
        {
            ControllerContext = new ControllerContext { HttpContext = httpContext },
        };
    }

    private static IApplicationRepository ApplicationRepository()
    {
        var applicationRepository = new Mock<IApplicationRepository>();
        applicationRepository
            .Setup(repository =>
                repository.FindOne(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(
                new Application
                {
                    Id = AppId,
                    Org = AppOwner,
                    DataTypes =
                    [
                        new DataType { Id = FormDataType },
                        new DataType { Id = SignatureDataType, TaskIds = [TaskId] },
                    ],
                }
            );
        return applicationRepository.Object;
    }

    /// <summary>
    /// The policies the controller asks for, all permitted unless a test says otherwise, counting the asks for sign.
    /// </summary>
    private sealed class Policies(bool signPermitted = true)
    {
        public int SignAsked { get; private set; }

        public IAuthorizationService Service
        {
            get
            {
                var service = new Mock<IAuthorizationService>();
                service
                    .Setup(s =>
                        s.AuthorizeAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<object?>(), It.IsAny<string>())
                    )
                    .ReturnsAsync(
                        (ClaimsPrincipal _, object? _, string policyName) =>
                        {
                            if (policyName == AuthzConstants.POLICY_INSTANCE_SIGN)
                            {
                                SignAsked++;
                                return signPermitted
                                    ? AuthorizationResult.Success()
                                    : AuthorizationResult.Failed();
                            }

                            return AuthorizationResult.Success();
                        }
                    );
                return service.Object;
            }
        }
    }

    private sealed record MutationHeaders(int? InstanceVersion = null, Guid? IdempotencyKey = null);

    private sealed record VisibleState(
        InstanceVersionResult Versions,
        ProcessStatus? ProcessStatus,
        string DataValues,
        string BlobsByDataElementId,
        int EventCount
    );

    private sealed record StagedState(string BlobNames, int PreparedMutationCount);
}
