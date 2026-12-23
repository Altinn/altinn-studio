using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Altinn.App.Api.Models;
using Altinn.App.Api.Tests.Data;
using Altinn.App.Api.Tests.Mocks;
using Altinn.App.Core.Constants;
using Altinn.App.Core.Features;
using Altinn.App.Core.Infrastructure.Clients.Pdf;
using Altinn.App.Core.Models.Process;
using Altinn.App.Core.Models.UserAction;
using Altinn.Authorization.ABAC.Xacml.JsonProfile;
using Altinn.Common.PEP.Interfaces;
using Altinn.Platform.Storage.Interface.Models;
using App.IntegrationTests.Mocks.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Moq;
using Xunit.Abstractions;
using IProcessClient = Altinn.App.Core.Internal.Process.IProcessClient;
using IProcessEngine = Altinn.App.Core.Internal.Process.IProcessEngine;

namespace Altinn.App.Api.Tests.Controllers;

/// <summary>
/// Every response that carries the instance carries its owner's national identity number, and the process history its
/// performers' numbers, as the caller, the app's setting and the PDF render decide.
/// </summary>
public class InstanceOwnerNationalIdentityNumberTests : ApiTestBase
{
    private const string Org = "tdd";
    private const string App = "permissive-app";
    private const int InstanceOwnerPartyId = TestAuthentication.DefaultUserPartyId;
    private const string FullNumber = "01039012345";
    private const string MaskedNumber = "010390*****";
    private const string BinaryDataType = "9edd53de-f46f-40a1-bb4d-3efb93dc113d";
    private const string ServiceOwnerOrgCode = "tdd";
    private const string SystemUserOrganizationNumber = "310702641";

    private readonly List<string> _createdInstanceIds = [];
    private readonly CapturingUserAction _userAction = new();

    // What Storage's process history holds for a user, the service owner, a system user and an organization.
    private readonly ProcessHistoryList _processHistory = new()
    {
        ProcessHistory =
        [
            new ProcessHistoryItem { EventType = "process_StartEvent", PerformedBy = FullNumber },
            new ProcessHistoryItem { EventType = "process_StartTask", PerformedBy = ServiceOwnerOrgCode },
            new ProcessHistoryItem { EventType = "process_EndTask", PerformedBy = SystemUserOrganizationNumber },
            new ProcessHistoryItem { EventType = "process_EndEvent", PerformedBy = "" },
        ],
    };

    public InstanceOwnerNationalIdentityNumberTests(ITestOutputHelper outputHelper)
        : base(outputHelper) { }

    public enum Caller
    {
        User,
        Org,
        SystemUser,
        ServiceOwner,
        OtherServiceOwner,
    }

    public enum Endpoint
    {
        Get,
        GetEnriched,
        Post,
        PostSimplified,
        ProcessNext,
        DataPost,
        DataPatch,
        DataPatchMultiple,
        DataDelete,
        UserAction,
        CompleteConfirmation,
        Substatus,
        DeleteInstance,
        ProcessHistory,
    }

    // Setting is the app's showFullNationalIdentityNumber, null when it isn't set.
    private sealed record Scenario(Caller Caller, bool? Setting, bool PdfRender, bool ExpectFull);

    private static readonly Scenario[] _scenarios =
    [
        new(Caller.User, Setting: null, PdfRender: false, ExpectFull: false),
        new(Caller.User, Setting: null, PdfRender: true, ExpectFull: false),
        new(Caller.User, Setting: true, PdfRender: false, ExpectFull: true),
        new(Caller.ServiceOwner, Setting: null, PdfRender: false, ExpectFull: true),
        new(Caller.ServiceOwner, Setting: null, PdfRender: true, ExpectFull: false),
        new(Caller.ServiceOwner, Setting: true, PdfRender: true, ExpectFull: true),
    ];

    public static TheoryData<Endpoint, Caller, bool?, bool, bool> EveryResponse()
    {
        var data = new TheoryData<Endpoint, Caller, bool?, bool, bool>();
        foreach (Endpoint endpoint in Enum.GetValues<Endpoint>())
        {
            foreach (var (caller, setting, pdfRender, expectFull) in _scenarios)
            {
                // Only the service owner may change the substatus, and only users and system users perform actions.
                if (
                    (endpoint == Endpoint.Substatus && caller != Caller.ServiceOwner)
                    || (endpoint == Endpoint.UserAction && caller == Caller.ServiceOwner)
                )
                {
                    continue;
                }

                data.Add(endpoint, caller, setting, pdfRender, expectFull);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(EveryResponse))]
    public async Task EveryResponse_CarriesTheNumber_AsTheCallerTheSettingAndThePdfRenderDecide(
        Endpoint endpoint,
        Caller caller,
        bool? showFullNationalIdentityNumber,
        bool pdfRender,
        bool expectFull
    )
    {
        await AssertResponseCarriesTheNumber(endpoint, caller, showFullNationalIdentityNumber, pdfRender, expectFull);
    }

    // Every caller, setting and PDF render, for a response built from the instance and one that is the instance.
    public static TheoryData<Endpoint, Caller, bool?, bool, bool> EveryCaller()
    {
        Scenario[] scenarios =
        [
            new(Caller.User, Setting: null, PdfRender: false, ExpectFull: false),
            new(Caller.Org, Setting: null, PdfRender: false, ExpectFull: false),
            new(Caller.SystemUser, Setting: null, PdfRender: false, ExpectFull: false),
            new(Caller.ServiceOwner, Setting: null, PdfRender: false, ExpectFull: true),
            new(Caller.User, Setting: null, PdfRender: true, ExpectFull: false),
            new(Caller.Org, Setting: null, PdfRender: true, ExpectFull: false),
            new(Caller.SystemUser, Setting: null, PdfRender: true, ExpectFull: false),
            new(Caller.ServiceOwner, Setting: null, PdfRender: true, ExpectFull: false),
            new(Caller.User, Setting: false, PdfRender: false, ExpectFull: false),
            new(Caller.Org, Setting: false, PdfRender: false, ExpectFull: false),
            new(Caller.SystemUser, Setting: false, PdfRender: false, ExpectFull: false),
            new(Caller.ServiceOwner, Setting: false, PdfRender: false, ExpectFull: true),
            new(Caller.User, Setting: false, PdfRender: true, ExpectFull: false),
            new(Caller.Org, Setting: false, PdfRender: true, ExpectFull: false),
            new(Caller.SystemUser, Setting: false, PdfRender: true, ExpectFull: false),
            new(Caller.ServiceOwner, Setting: false, PdfRender: true, ExpectFull: false),
            new(Caller.User, Setting: true, PdfRender: false, ExpectFull: true),
            new(Caller.Org, Setting: true, PdfRender: false, ExpectFull: true),
            new(Caller.SystemUser, Setting: true, PdfRender: false, ExpectFull: true),
            new(Caller.ServiceOwner, Setting: true, PdfRender: false, ExpectFull: true),
            new(Caller.User, Setting: true, PdfRender: true, ExpectFull: true),
            new(Caller.Org, Setting: true, PdfRender: true, ExpectFull: true),
            new(Caller.SystemUser, Setting: true, PdfRender: true, ExpectFull: true),
            new(Caller.ServiceOwner, Setting: true, PdfRender: true, ExpectFull: true),
        ];
        var data = new TheoryData<Endpoint, Caller, bool?, bool, bool>();
        foreach (Endpoint endpoint in new[] { Endpoint.Get, Endpoint.DataPatchMultiple, Endpoint.ProcessHistory })
        {
            foreach (var (caller, setting, pdfRender, expectFull) in scenarios)
            {
                data.Add(endpoint, caller, setting, pdfRender, expectFull);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(EveryCaller))]
    public async Task EveryCaller_GetsTheNumber_AsTheSettingAndThePdfRenderDecide(
        Endpoint endpoint,
        Caller caller,
        bool? showFullNationalIdentityNumber,
        bool pdfRender,
        bool expectFull
    )
    {
        await AssertResponseCarriesTheNumber(endpoint, caller, showFullNationalIdentityNumber, pdfRender, expectFull);
    }

    // A service owner token for an organization other than the app's owner, which the app's policy lets read the
    // instance. It is not the app's service owner, so it is masked like any other organization.
    [Theory]
    [InlineData(Endpoint.Get)]
    [InlineData(Endpoint.ProcessHistory)]
    public async Task AnotherServiceOwner_GetsTheNumberMasked(Endpoint endpoint)
    {
        await AssertResponseCarriesTheNumber(
            endpoint,
            Caller.OtherServiceOwner,
            showFullNationalIdentityNumber: null,
            pdfRender: false,
            expectFull: false
        );
    }

    [Fact]
    public async Task MaskedResponse_LeavesTheInstanceTheAppHoldsWithTheFullNumber()
    {
        InstanceResponse created = await CreateInstance();
        using HttpClient client = GetClient(
            Caller.User,
            showFullNationalIdentityNumber: null,
            pdfRender: false,
            Endpoint.UserAction
        );

        (HttpStatusCode status, string body) = await Call(client, Endpoint.UserAction, created);

        Assert.Equal(HttpStatusCode.OK, status);
        AssertNumber(body, Endpoint.UserAction, expectFull: false);
        Instance held = Assert.IsType<Instance>(_userAction.Instance);
        Assert.Equal(FullNumber, held.InstanceOwner.PersonNumber);
    }

    [Fact]
    public async Task MaskedProcessHistory_LeavesTheHistoryTheAppHoldsWithTheFullNumber()
    {
        InstanceResponse created = await CreateInstance();
        using HttpClient client = GetClient(
            Caller.User,
            showFullNationalIdentityNumber: null,
            pdfRender: false,
            Endpoint.ProcessHistory
        );

        (HttpStatusCode status, string body) = await Call(client, Endpoint.ProcessHistory, created);

        Assert.Equal(HttpStatusCode.OK, status);
        AssertNumber(body, Endpoint.ProcessHistory, expectFull: false);
        Assert.Equal(FullNumber, _processHistory.ProcessHistory[0].PerformedBy);
    }

    [Fact]
    public async Task UnknownUserAction_AnswersWithTheNumberMasked()
    {
        InstanceResponse created = await CreateInstance();
        using HttpClient client = GetClient(
            Caller.User,
            showFullNationalIdentityNumber: null,
            pdfRender: false,
            Endpoint.UserAction
        );

        using HttpResponseMessage response = await client.PostAsync(
            $"/{Org}/{App}/instances/{created.Id}/actions",
            Json("""{"action": "no-such-action"}""")
        );
        string body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Contains(MaskedNumber, body, StringComparison.Ordinal);
        Assert.DoesNotContain(FullNumber, body, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(ProcessErrorType.Conflict)]
    [InlineData(ProcessErrorType.Internal)]
    public async Task FailingUserAction_AnswersWithTheNumberMasked(ProcessErrorType errorType)
    {
        InstanceResponse created = await CreateInstance();
        using HttpClient client = GetClient(
            Caller.User,
            showFullNationalIdentityNumber: null,
            pdfRender: false,
            Endpoint.UserAction,
            new FailingUserAction(errorType)
        );

        using HttpResponseMessage response = await client.PostAsync(
            $"/{Org}/{App}/instances/{created.Id}/actions",
            Json($$"""{"action": "{{FailingUserAction.ActionId}}"}""")
        );
        string body = await response.Content.ReadAsStringAsync();

        Assert.False(response.IsSuccessStatusCode);
        Assert.Contains(MaskedNumber, body, StringComparison.Ordinal);
        Assert.DoesNotContain(FullNumber, body, StringComparison.Ordinal);
    }

    public override async Task DisposeAsync()
    {
        foreach (string instanceId in _createdInstanceIds)
        {
            TestData.DeleteInstanceAndData(Org, App, instanceId);
        }

        await base.DisposeAsync();
    }

    private async Task AssertResponseCarriesTheNumber(
        Endpoint endpoint,
        Caller caller,
        bool? showFullNationalIdentityNumber,
        bool pdfRender,
        bool expectFull
    )
    {
        InstanceResponse created = await CreateInstance();
        using HttpClient client = GetClient(caller, showFullNationalIdentityNumber, pdfRender, endpoint);

        (HttpStatusCode status, string body) = await Call(client, endpoint, created);

        Assert.True(
            status is HttpStatusCode.OK or HttpStatusCode.Created,
            $"{endpoint} answered {(int)status}: {body}"
        );
        AssertNumber(body, endpoint, expectFull);
    }

    private static void AssertNumber(string body, Endpoint endpoint, bool expectFull)
    {
        string expected = expectFull ? FullNumber : MaskedNumber;
        using JsonDocument document = JsonDocument.Parse(body);
        if (!expectFull)
        {
            Assert.DoesNotContain(FullNumber, body, StringComparison.Ordinal);
        }

        if (endpoint == Endpoint.ProcessHistory)
        {
            string?[] performers =
            [
                .. document
                    .RootElement.GetProperty("processHistory")
                    .EnumerateArray()
                    .Select(item => item.GetProperty("performedBy").GetString()),
            ];
            // Organization codes and numbers are never masked.
            Assert.Equal(new[] { expected, ServiceOwnerOrgCode, SystemUserOrganizationNumber, "" }, performers);
            return;
        }

        JsonElement instance = endpoint switch
        {
            Endpoint.DataPost
            or Endpoint.DataPatch
            or Endpoint.DataPatchMultiple
            or Endpoint.DataDelete
            or Endpoint.UserAction => document.RootElement.GetProperty("instance"),
            _ => document.RootElement,
        };
        JsonElement owner = instance.GetProperty("instanceOwner");
        Assert.Equal(expected, owner.GetProperty("personNumber").GetString());

        bool carriesTheOwnersParty =
            endpoint
            is Endpoint.Get
                or Endpoint.GetEnriched
                or Endpoint.Post
                or Endpoint.PostSimplified
                or Endpoint.ProcessNext;
        if (carriesTheOwnersParty)
        {
            Assert.Equal(expected, owner.GetProperty("party").GetProperty("ssn").GetString());
        }
    }

    private async Task<InstanceResponse> CreateInstance()
    {
        using HttpClient client = GetRootedClient(Org, App);
        var (instance, _) = await InstancesControllerFixture.CreateInstanceSimplified(
            Org,
            App,
            InstanceOwnerPartyId,
            client,
            TestAuthentication.GetUserToken(TestAuthentication.DefaultUserId, InstanceOwnerPartyId)
        );
        _createdInstanceIds.Add(instance.Id);
        return instance;
    }

    private HttpClient GetClient(
        Caller caller,
        bool? showFullNationalIdentityNumber,
        bool pdfRender,
        Endpoint endpoint,
        IUserAction? userAction = null
    )
    {
        var pdp = new Mock<IPDP>();
        pdp.Setup(p => p.GetDecisionForRequest(It.IsAny<XacmlJsonRequestRoot>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new XacmlJsonResponse { Response = [new XacmlJsonResult { Decision = "Permit" }] });
        var processEngine = new Mock<IProcessEngine>(MockBehavior.Strict);
        processEngine
            .Setup(p => p.Next(It.IsAny<ProcessNextRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                (ProcessNextRequest request, CancellationToken _) =>
                    new ProcessChangeResult
                    {
                        Success = true,
                        ProcessStateChange = new ProcessStateChange { NewProcessState = request.Instance.Process },
                    }
            );

        OverrideServicesForThisTest = services =>
        {
            services.RemoveAll<IPDP>();
            services.AddSingleton(pdp.Object);
            // The process moves nowhere: the response only reloads the instance it answers with.
            if (endpoint == Endpoint.ProcessNext)
            {
                services.AddSingleton(processEngine.Object);
            }
            services.AddSingleton<IUserAction>(userAction ?? _userAction);
            if (endpoint == Endpoint.ProcessHistory)
            {
                services.AddSingleton<IProcessClient>(sp => new ProcessClientWithHistory(
                    ActivatorUtilities.CreateInstance<ProcessClientMock>(sp),
                    _processHistory
                ));
            }
            if (showFullNationalIdentityNumber is { } setting)
            {
                services.AddSingleton(
                    AppFilesMutationHook.ApplicationMetadata(metadata =>
                        metadata.ShowFullNationalIdentityNumber = setting
                    )
                );
            }
        };

        HttpClient client = GetRootedClient(Org, App);
        string token = caller switch
        {
            Caller.User => TestAuthentication.GetUserToken(TestAuthentication.DefaultUserId, InstanceOwnerPartyId),
            Caller.Org => TestAuthentication.GetOrgToken(),
            Caller.SystemUser => TestAuthentication.GetSystemUserToken(),
            Caller.ServiceOwner => TestAuthentication.GetServiceOwnerToken(org: Org),
            Caller.OtherServiceOwner => TestAuthentication.GetServiceOwnerToken(orgNumber: "974760673", org: "brg"),
            _ => throw new ArgumentOutOfRangeException(nameof(caller), caller, null),
        };
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(AuthorizationSchemes.Bearer, token);
        if (pdfRender)
        {
            client.DefaultRequestHeaders.Add("Cookie", $"{PdfGeneratorClient.RenderCookieName}=true");
        }

        return client;
    }

    private async Task<(HttpStatusCode Status, string Body)> Call(
        HttpClient client,
        Endpoint endpoint,
        InstanceResponse instance
    )
    {
        string instancePath = $"/{Org}/{App}/instances/{instance.Id}";
        Guid formDataGuid = Guid.Parse(Assert.Single(instance.Data, data => data.DataType == "default").Id);
        using HttpResponseMessage response = endpoint switch
        {
            Endpoint.Get => await client.GetAsync(instancePath),
            Endpoint.GetEnriched => await client.GetAsync($"{instancePath}/enriched"),
            Endpoint.Post => await client.PostAsync(
                $"/{Org}/{App}/instances?instanceOwnerPartyId={InstanceOwnerPartyId}",
                Json("")
            ),
            Endpoint.PostSimplified => await client.PostAsync(
                $"/{Org}/{App}/instances/create",
                Json($$$"""{"instanceOwner": {"partyId": "{{{InstanceOwnerPartyId}}}"}}""")
            ),
            Endpoint.ProcessNext => await client.PutAsync($"{instancePath}/process/next?returnInstance=true", null),
            Endpoint.DataPost => await PostBinaryData(client, instancePath),
            Endpoint.DataPatch => await client.PatchAsync(
                $"{instancePath}/data/{formDataGuid}",
                Json("""{"patch": [], "ignoredValidators": []}""")
            ),
            Endpoint.DataPatchMultiple => await client.PatchAsync(
                $"{instancePath}/data",
                Json($$"""{"patches": [{"dataElementId": "{{formDataGuid}}", "patch": []}], "ignoredValidators": []}""")
            ),
            Endpoint.DataDelete => await DeleteData(client, instancePath),
            Endpoint.UserAction => await client.PostAsync(
                $"{instancePath}/actions",
                Json($$"""{"action": "{{CapturingUserAction.ActionId}}"}""")
            ),
            Endpoint.CompleteConfirmation => await client.PostAsync($"{instancePath}/complete", null),
            Endpoint.Substatus => await client.PutAsync($"{instancePath}/substatus", Json("""{"label": "checked"}""")),
            Endpoint.DeleteInstance => await client.DeleteAsync($"{instancePath}?hard=true"),
            Endpoint.ProcessHistory => await client.GetAsync($"{instancePath}/process/history"),
            _ => throw new ArgumentOutOfRangeException(nameof(endpoint), endpoint, null),
        };

        string body = await response.Content.ReadAsStringAsync();
        OutputHelper.WriteLine($"{endpoint}: {(int)response.StatusCode} {body}");
        if (endpoint is Endpoint.Post or Endpoint.PostSimplified && response.IsSuccessStatusCode)
        {
            using JsonDocument created = JsonDocument.Parse(body);
            _createdInstanceIds.Add(created.RootElement.GetProperty("id").GetString() ?? "");
        }

        return (response.StatusCode, body);
    }

    private static async Task<HttpResponseMessage> PostBinaryData(HttpClient client, string instancePath)
    {
        using var content = new ByteArrayContent([1, 2, 3])
        {
            Headers =
            {
                ContentType = new MediaTypeHeaderValue("application/octet-stream"),
                ContentDisposition = new ContentDispositionHeaderValue("attachment") { FileName = "attachment.bin" },
            },
        };
        return await client.PostAsync($"{instancePath}/data/{BinaryDataType}", content);
    }

    private static async Task<HttpResponseMessage> DeleteData(HttpClient client, string instancePath)
    {
        using HttpResponseMessage posted = await PostBinaryData(client, instancePath);
        string postedBody = await posted.Content.ReadAsStringAsync();
        Assert.True(posted.IsSuccessStatusCode, postedBody);
        using JsonDocument document = JsonDocument.Parse(postedBody);
        string dataGuid = document.RootElement.GetProperty("newDataElementId").GetString() ?? "";
        return await client.DeleteAsync($"{instancePath}/data/{dataGuid}");
    }

    private static StringContent Json(string json) => new(json, Encoding.UTF8, "application/json");

    // Serves the app's process definition, and the same process history object on every read, as the app holds it.
    private sealed class ProcessClientWithHistory(IProcessClient processClient, ProcessHistoryList history)
        : IProcessClient
    {
        public Stream GetProcessDefinition() => processClient.GetProcessDefinition();

        public Task<ProcessHistoryList> GetProcessHistory(
            string instanceGuid,
            string instanceOwnerPartyId,
            StorageAuthenticationMethod? authenticationMethod = null,
            CancellationToken cancellationToken = default
        ) => Task.FromResult(history);
    }

    // Holds on to the instance the app hands its hooks, to show that masking the response leaves it alone.
    private sealed class CapturingUserAction : IUserAction
    {
        public const string ActionId = "capture-instance";

        public string Id => ActionId;

        public Instance? Instance { get; private set; }

        public Task<UserActionResult> HandleAction(UserActionContext context)
        {
            Instance = context.DataMutator.Instance;
            return Task.FromResult(UserActionResult.SuccessResult());
        }
    }

    private sealed class FailingUserAction(ProcessErrorType errorType) : IUserAction
    {
        public const string ActionId = "fail";

        public string Id => ActionId;

        public Task<UserActionResult> HandleAction(UserActionContext context) =>
            Task.FromResult(
                UserActionResult.FailureResult(
                    new ActionError { Code = "failed", Message = "The action failed" },
                    errorType: errorType
                )
            );
    }
}
