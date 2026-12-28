#nullable disable

using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web;
using Altinn.Authorization.ABAC.Xacml.JsonProfile;
using Altinn.Common.AccessToken.Services;
using Altinn.Common.PEP.Interfaces;
using Altinn.Platform.Storage.Authorization;
using Altinn.Platform.Storage.Clients;
using Altinn.Platform.Storage.Configuration;
using Altinn.Platform.Storage.Controllers;
using Altinn.Platform.Storage.Exceptions;
using Altinn.Platform.Storage.Helpers;
using Altinn.Platform.Storage.Interface.Enums;
using Altinn.Platform.Storage.Interface.Models;
using Altinn.Platform.Storage.Models;
using Altinn.Platform.Storage.Repository;
using Altinn.Platform.Storage.Services;
using Altinn.Platform.Storage.UnitTest.Extensions;
using Altinn.Platform.Storage.UnitTest.Fixture;
using Altinn.Platform.Storage.UnitTest.Mocks;
using Altinn.Platform.Storage.UnitTest.Mocks.Authentication;
using Altinn.Platform.Storage.UnitTest.Mocks.Clients;
using Altinn.Platform.Storage.UnitTest.Mocks.Repository;
using Altinn.Platform.Storage.UnitTest.Utils;
using Altinn.Platform.Storage.Wrappers;
using AltinnCore.Authentication.Constants;
using AltinnCore.Authentication.JwtCookie;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Wolverine;
using Xunit;
using Substatus = Altinn.Platform.Storage.Interface.Models.Substatus;

namespace Altinn.Platform.Storage.UnitTest.TestingControllers;

/// <summary>
/// Constructor.
/// </summary>
public class InstancesControllerTests : IAsyncLifetime
{
    public enum GuardedInstanceUpdateRoute
    {
        Delete,
        Complete,
        Substatus,
        PresentationTexts,
        DataValues,
    }

    private const string BasePath = "storage/api/v1/instances";

    /// <summary>
    /// System user with roles for party 1337 in data/roles/system_49913a53. The tdd/authlevel-4* test app
    /// policies admit it directly by this id, whatever the party, so those tests do not depend on roles.
    /// </summary>
    private const string SystemUserId = "49913a53-0bf9-47fc-9cad-6aa3dc825008";

    private readonly TestApplicationFactory<InstancesController> _factory = new();

    public Task InitializeAsync() => Task.CompletedTask;

    public Task DisposeAsync() => _factory.DisposeAsync().AsTask();

    /// <summary>
    /// Test case: User has to low authentication level.
    /// Expected: Returns status forbidden.
    /// </summary>
    [Fact]
    public async Task Get_UserHasTooLowAuthLv_ReturnsStatusForbidden()
    {
        // Arrange
        int instanceOwnerPartyId = 1337;
        string instanceGuid = "20475edd-dc38-4ae0-bd64-1b20643f506c";
        string requestUri = $"{BasePath}/{instanceOwnerPartyId}/{instanceGuid}";

        HttpClient client = GetTestClient();
        string token = PrincipalUtil.GetToken(3, 1337, 0);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        // Act
        HttpResponseMessage response = await client.GetAsync(requestUri);

        // Assert
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    /// <summary>
    /// Test case: User has to low authentication level.
    /// Expected: Returns status forbidden.
    /// </summary>
    [Fact]
    public async Task GetByGuid_UserHasTooLowAuthLv_ReturnsStatusForbidden()
    {
        // Arrange
        string instanceGuid = "20475edd-dc38-4ae0-bd64-1b20643f506c";
        string requestUri = $"{BasePath}/{instanceGuid}";

        HttpClient client = GetTestClient();
        string token = PrincipalUtil.GetToken(3, 1337, 0);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        // Act
        HttpResponseMessage response = await client.GetAsync(requestUri);

        // Assert
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Theory]
    [InlineData("", 1L)]
    [InlineData(PrincipalUtil.AltinnPortalUserScope, null)]
    [InlineData("altinn:instances.read", null)]
    [InlineData("something", 1L)]
    public async Task Get_One_Ok(string scope, long? invalidScopeRequests)
    {
        // Arrange
        int instanceOwnerPartyId = 1337;
        string instanceGuid = "46133fb5-a9f2-45d4-90b1-f6d93ad40713";
        string requestUri = $"{BasePath}/{instanceOwnerPartyId}/{instanceGuid}";

        HttpClient client = GetTestClient();
        string token = PrincipalUtil.GetToken(3, 1337, 3, scopes: [scope]);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        // Act
        HttpResponseMessage response = await client.GetAsync(requestUri);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        string responseContent = await response.Content.ReadAsStringAsync();
        Instance instance = JsonConvert.DeserializeObject<Instance>(responseContent);
        Assert.Equal("1337", instance.InstanceOwner.PartyId);
        await _testTelemetry.AssertRequestsWithInvalidScopesCountAsync(invalidScopeRequests);
    }

    [Theory]
    [InlineData("", 1L)]
    [InlineData(PrincipalUtil.AltinnPortalUserScope, null)]
    [InlineData("altinn:instances.read", null)]
    [InlineData("something", 1L)]
    public async Task GetByGuid_One_Ok(string scope, long? invalidScopeRequests)
    {
        // Arrange
        string instanceGuid = "46133fb5-a9f2-45d4-90b1-f6d93ad40713";
        string requestUri = $"{BasePath}/{instanceGuid}";

        HttpClient client = GetTestClient();
        string token = PrincipalUtil.GetToken(3, 1337, 3, scopes: [scope]);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        // Act
        HttpResponseMessage response = await client.GetAsync(requestUri);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        string responseContent = await response.Content.ReadAsStringAsync();
        Instance instance = JsonConvert.DeserializeObject<Instance>(responseContent);
        Assert.Equal("1337/46133fb5-a9f2-45d4-90b1-f6d93ad40713", instance.Id);
        await _testTelemetry.AssertRequestsWithInvalidScopesCountAsync(invalidScopeRequests);
    }

    [Fact]
    public async Task Get_One_Twice_Ok()
    {
        // Arrange
        int instanceOwnerPartyId = 1337;
        string instanceGuid = "377efa97-80ee-4cc6-8d48-09de12cc273d";
        string requestUri = $"{BasePath}/{instanceOwnerPartyId}/{instanceGuid}";

        HttpClient client = GetTestClient();
        string token = PrincipalUtil.GetToken(3, 1337, 3);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        // Act
        _requestTracker.Clear();
        HttpResponseMessage response = await client.GetAsync(requestUri);
        HttpResponseMessage response2 = await client.GetAsync(requestUri);

        // Assert
        Assert.Equal(
            1,
            _requestTracker.GetRequestCount(
                "GetDecisionForRequest1337/377efa97-80ee-4cc6-8d48-09de12cc273d"
            )
        );
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        string responseContent = await response.Content.ReadAsStringAsync();
        Instance instance = JsonConvert.DeserializeObject<Instance>(responseContent);
        Assert.Equal("1337", instance.InstanceOwner.PartyId);
        Assert.Equal(HttpStatusCode.OK, response2.StatusCode);
    }

    [Fact]
    public async Task GetByGuid_One_Twice_Ok()
    {
        // Arrange
        string instanceGuid = "377efa97-80ee-4cc6-8d48-09de12cc273d";
        string requestUri = $"{BasePath}/{instanceGuid}";

        HttpClient client = GetTestClient();
        string token = PrincipalUtil.GetToken(3, 1337, 3);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        // Act
        _requestTracker.Clear();
        HttpResponseMessage response = await client.GetAsync(requestUri);
        HttpResponseMessage response2 = await client.GetAsync(requestUri);

        // Assert
        Assert.Equal(
            1,
            _requestTracker.GetRequestCount(
                "GetDecisionForRequest1337/377efa97-80ee-4cc6-8d48-09de12cc273d"
            )
        );
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        string responseContent = await response.Content.ReadAsStringAsync();
        Instance instance = JsonConvert.DeserializeObject<Instance>(responseContent);
        Assert.Equal("1337/377efa97-80ee-4cc6-8d48-09de12cc273d", instance.Id);
        Assert.Equal(HttpStatusCode.OK, response2.StatusCode);
    }

    [Fact]
    public async Task Get_One_With_SyncAdapterScope_Ok()
    {
        // Arrange
        int instanceOwnerPartyId = 1337;
        string instanceGuid = "377efa97-80ee-4cc6-8d48-09de12cc273d";
        string requestUri = $"{BasePath}/{instanceOwnerPartyId}/{instanceGuid}";

        HttpClient client = GetTestClient();
        string token = PrincipalUtil.GetOrgToken(
            "foo",
            scope: "altinn:storage/instances.syncadapter"
        );
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        // Act
        _requestTracker.Clear();
        HttpResponseMessage response = await client.GetAsync(requestUri);

        // Assert
        Assert.Equal(
            0,
            _requestTracker.GetRequestCount(
                "GetDecisionForRequest1337/377efa97-80ee-4cc6-8d48-09de12cc273d"
            )
        ); // We should not be hitting the PDP as sync adapter
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        string responseContent = await response.Content.ReadAsStringAsync();
        Instance instance = JsonConvert.DeserializeObject<Instance>(responseContent);
        Assert.Equal("1337", instance.InstanceOwner.PartyId);
    }

    [Fact]
    public async Task GetByGuid_One_With_SyncAdapterScope_Ok()
    {
        // Arrange
        string instanceGuid = "377efa97-80ee-4cc6-8d48-09de12cc273d";
        string requestUri = $"{BasePath}/{instanceGuid}";

        HttpClient client = GetTestClient();
        string token = PrincipalUtil.GetOrgToken(
            "foo",
            scope: "altinn:storage/instances.syncadapter"
        );
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        // Act
        _requestTracker.Clear();
        HttpResponseMessage response = await client.GetAsync(requestUri);

        // Assert
        Assert.Equal(
            0,
            _requestTracker.GetRequestCount(
                "GetDecisionForRequest1337/377efa97-80ee-4cc6-8d48-09de12cc273d"
            )
        ); // We should not be hitting the PDP as sync adapter
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        string responseContent = await response.Content.ReadAsStringAsync();
        Instance instance = JsonConvert.DeserializeObject<Instance>(responseContent);
        Assert.Equal("1337/377efa97-80ee-4cc6-8d48-09de12cc273d", instance.Id);
    }

    /// <summary>
    /// Test case: User tries to access element that he is not authorized for
    /// Expected: Returns status forbidden.
    /// </summary>
    [Fact]
    public async Task Get_ReponseIsDeny_ReturnsStatusForbidden()
    {
        // Arrange
        int instanceOwnerPartyId = 1337;
        string instanceGuid = "23d6aa98-df3b-4982-8d8a-8fe67a53b828";
        string requestUri = $"{BasePath}/{instanceOwnerPartyId}/{instanceGuid}";

        HttpClient client = GetTestClient();
        string token = PrincipalUtil.GetToken(1, 50001, 3);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        // Act
        HttpResponseMessage response = await client.GetAsync(requestUri);

        // Assert
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    /// <summary>
    /// Test case: User tries to access element that he is not authorized for
    /// Expected: Returns status forbidden.
    /// </summary>
    [Fact]
    public async Task GetByGuid_ReponseIsDeny_ReturnsStatusForbidden()
    {
        // Arrange
        string instanceGuid = "23d6aa98-df3b-4982-8d8a-8fe67a53b828";
        string requestUri = $"{BasePath}/{instanceGuid}";

        HttpClient client = GetTestClient();
        string token = PrincipalUtil.GetToken(1, 50001, 3);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        // Act
        HttpResponseMessage response = await client.GetAsync(requestUri);

        // Assert
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    /// <summary>
    /// Test case: A caller asks for an instance that does not exist.
    /// Expected: 404 without asking the PDP.
    /// </summary>
    [Theory]
    [InlineData("1337/")]
    [InlineData("")]
    public async Task Get_MissingInstance_ReturnsNotFoundWithoutPdp(string partyPrefix)
    {
        // Arrange
        Guid instanceGuid = Guid.NewGuid();
        string requestUri = $"{BasePath}/{partyPrefix}{instanceGuid}";
        Mock<IPDP> pdpMock = CreatePdpMock("Permit");
        HttpClient client = GetTestClient(pdpMock: pdpMock);
        string token = PrincipalUtil.GetToken(3, 1337, 3);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        // Act
        HttpResponseMessage response = await client.GetAsync(requestUri);
        ProblemDetails problem = await response.Content.ReadFromJsonAsync<ProblemDetails>();

        // Assert
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("instance_not_found", problem.Type);
        Assert.Equal($"Unable to find instance {instanceGuid}", problem.Detail);
        pdpMock.Verify(
            pdp =>
                pdp.GetDecisionForRequest(
                    It.IsAny<XacmlJsonRequestRoot>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Never()
        );
    }

    /// <summary>
    /// Test case: A caller updates the substatus, presentation texts or data values of an instance
    /// that does not exist.
    /// Expected: The instance_not_found problem, naming only the instance guid.
    /// </summary>
    [Theory]
    [InlineData("substatus", "{\"label\":\"label\"}")]
    [InlineData("presentationtexts", "{\"texts\":{\"key\":\"value\"}}")]
    [InlineData("datavalues", "{\"values\":{\"key\":\"value\"}}")]
    public async Task InstanceUpdate_MissingInstance_ReturnsInstanceNotFoundProblem(
        string endpoint,
        string body
    )
    {
        // Arrange
        Guid instanceGuid = Guid.NewGuid();
        string requestUri = $"{BasePath}/1337/{instanceGuid}/{endpoint}";
        HttpClient client = GetTestClient();
        string token = PrincipalUtil.GetToken(3, 1337, 3);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        // Act
        HttpResponseMessage response = await client.PutAsync(
            requestUri,
            new StringContent(body, Encoding.UTF8, "application/json")
        );
        ProblemDetails problem = await response.Content.ReadFromJsonAsync<ProblemDetails>();

        // Assert
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("instance_not_found", problem.Type);
        Assert.Equal($"Unable to find instance {instanceGuid}.", problem.Detail);
    }

    /// <summary>
    /// Test case: The Dialogporten sync adapter asks for an instance that does not exist.
    /// Expected: 404. The Dialogporten adapter treats a 404 as a deleted instance.
    /// </summary>
    [Fact]
    public async Task Get_MissingInstance_SyncAdapter_ReturnsNotFound()
    {
        // Arrange
        string requestUri = $"{BasePath}/1337/{Guid.NewGuid()}";
        HttpClient client = GetTestClient();
        string token = PrincipalUtil.GetOrgToken(
            "digdir",
            scope: "altinn:storage/instances.syncadapter"
        );
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        // Act
        HttpResponseMessage response = await client.GetAsync(requestUri);

        // Assert
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    /// <summary>
    /// Test case: Altinn Authorization gives no decision for an existing instance.
    /// Expected: 503 with a problem body, so the caller knows a retry may succeed.
    /// </summary>
    [Theory]
    [InlineData(null)]
    [InlineData("Indeterminate")]
    public async Task Get_PdpGivesNoDecision_ReturnsServiceUnavailable(string decision)
    {
        // Arrange
        string requestUri = $"{BasePath}/1337/46133fb5-a9f2-45d4-90b1-f6d93ad40713";
        HttpClient client = GetTestClient(pdpMock: CreatePdpMock(decision));
        string token = PrincipalUtil.GetToken(3, 1337, 3);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        // Act
        HttpResponseMessage response = await client.GetAsync(requestUri);

        // Assert
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        ProblemDetails problem = await response.Content.ReadFromJsonAsync<ProblemDetails>();
        Assert.Equal("authorization_unavailable", problem?.Type);
    }

    private static Mock<IPDP> CreatePdpMock(string decision)
    {
        Mock<IPDP> pdpMock = new();
        pdpMock
            .Setup(pdp =>
                pdp.GetDecisionForRequest(
                    It.IsAny<XacmlJsonRequestRoot>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(
                decision is null
                    ? null
                    : new XacmlJsonResponse
                    {
                        Response = [new XacmlJsonResult { Decision = decision }],
                    }
            );
        return pdpMock;
    }

    /// <summary>
    /// Test case: Reading the instance from the repository fails.
    /// Expected: Returns status internal server error, not not found.
    /// </summary>
    [Theory]
    [InlineData("1337/23d6aa98-df3b-4982-8d8a-8fe67a53b828")]
    [InlineData("23d6aa98-df3b-4982-8d8a-8fe67a53b828")]
    public async Task Get_RepositoryThrows_ReturnsInternalServerError(string instancePath)
    {
        // Arrange
        string requestUri = $"{BasePath}/{instancePath}";

        Mock<IInstanceRepository> repositoryMock = new();
        repositoryMock
            .Setup(r => r.GetOne(It.IsAny<Guid>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("database unavailable"));

        HttpClient client = GetTestClient(repositoryMock);
        string token = PrincipalUtil.GetToken(3, 1337, 3);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        // Act
        HttpResponseMessage response = await client.GetAsync(requestUri);

        // Assert
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
    }

    /// <summary>
    /// Test case: Response is deny.
    /// Expected: Returns status forbidden.
    /// </summary>
    [Fact]
    public async Task Post_ReponseIsDeny_ReturnsStatusForbidden()
    {
        // Arrange
        string appId = "tdd/endring-av-navn";
        string requestUri = $"{BasePath}?appId={appId}";

        HttpClient client = GetTestClient();
        string token = PrincipalUtil.GetToken(-1, 1);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        // Laste opp test instance..
        Instance instance = new Instance()
        {
            InstanceOwner = new InstanceOwner() { PartyId = "1337" },
            Org = "tdd",
            AppId = "tdd/endring-av-navn",
        };

        // Act
        HttpResponseMessage response = await client.PostAsync(
            requestUri,
            JsonContent.Create(instance, new MediaTypeHeaderValue("application/json"))
        );

        // Assert
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    /// <summary>
    /// Test case: Sync adapters should not be allowed to create instances (only update data values and delete).
    /// Expected: Returns status forbidden.
    /// </summary>
    [Fact]
    public async Task Post_ReponseIsDenyForSyncAdapter_ReturnsStatusForbidden()
    {
        // Arrange
        string appId = "tdd/endring-av-navn";
        string requestUri = $"{BasePath}?appId={appId}";

        HttpClient client = GetTestClient();
        string token = PrincipalUtil.GetOrgToken(
            "foo",
            scope: "altinn:storage/instances.syncadapter"
        );
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        // Laste opp test instance..
        Instance instance = new Instance()
        {
            InstanceOwner = new InstanceOwner() { PartyId = "1337" },
            Org = "tdd",
            AppId = "tdd/endring-av-navn",
        };

        // Act
        HttpResponseMessage response = await client.PostAsync(
            requestUri,
            JsonContent.Create(instance, new MediaTypeHeaderValue("application/json"))
        );

        // Assert
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    /// <summary>
    /// Test case: User has to low authentication level.
    /// Expected: Returns status forbidden.
    /// </summary>
    [Fact]
    public async Task Post_UserHasTooLowAuthLv_ReturnsStatusForbidden()
    {
        // Arrange
        string appId = "tdd/endring-av-navn";
        string requestUri = $"{BasePath}?appId={appId}";

        HttpClient client = GetTestClient();
        string token = PrincipalUtil.GetToken(3, 1337, 0);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        // Laste opp test instance..
        Instance instance = new Instance()
        {
            InstanceOwner = new InstanceOwner() { PartyId = "1337" },
            Org = "tdd",
            AppId = "tdd/endring-av-navn",
        };

        // Act
        HttpResponseMessage response = await client.PostAsync(
            requestUri,
            JsonContent.Create(instance, new MediaTypeHeaderValue("application/json"))
        );

        // Assert
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    /// <summary>
    /// Test case: User has to low authentication level.
    /// Expected: Returns status forbidden.
    /// </summary>
    [Theory]
    [InlineData("", 1L)]
    [InlineData(PrincipalUtil.AltinnPortalUserScope, null)]
    [InlineData("altinn:instances.write", null)]
    [InlineData("something", 1L)]
    public async Task Post_Ok(string scope, long? invalidScopeRequests)
    {
        // Arrange
        string appId = "tdd/endring-av-navn";
        string requestUri = $"{BasePath}?appId={appId}";

        HttpClient client = GetTestClient();
        string token = PrincipalUtil.GetToken(3, 1337, 3, scopes: [scope]);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        Instance instance = new Instance { InstanceOwner = new InstanceOwner { PartyId = "1337" } };

        // Act
        HttpResponseMessage response = await client.PostAsync(
            requestUri,
            JsonContent.Create(instance, new MediaTypeHeaderValue("application/json"))
        );

        // Assert
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(
            "application/json; charset=utf-8",
            response.Content.Headers.ContentType.ToString()
        );
        string json = await response.Content.ReadAsStringAsync();
        Instance createdInstance = JsonConvert.DeserializeObject<Instance>(json);
        Assert.NotNull(createdInstance);
        await _testTelemetry.AssertRequestsWithInvalidScopesCountAsync(invalidScopeRequests);
    }

    [Theory]
    [InlineData("", 1L)]
    [InlineData("altinn:serviceowner/instances.write", null)]
    public async Task Post_Org_Ok(string scope, long? invalidScopeRequests)
    {
        // Arrange
        string appId = "tdd/endring-av-navn";
        string requestUri = $"{BasePath}?appId={appId}";

        HttpClient client = GetTestClient();
        string token = PrincipalUtil.GetOrgToken("tdd", scope: scope);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        Instance instance = new Instance { InstanceOwner = new InstanceOwner { PartyId = "1337" } };

        // Act
        HttpResponseMessage response = await client.PostAsync(
            requestUri,
            JsonContent.Create(instance, new MediaTypeHeaderValue("application/json"))
        );

        // Assert
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(
            "application/json; charset=utf-8",
            response.Content.Headers.ContentType.ToString()
        );
        string json = await response.Content.ReadAsStringAsync();
        Instance createdInstance = JsonConvert.DeserializeObject<Instance>(json);
        Assert.NotNull(createdInstance);
        await _testTelemetry.AssertRequestsWithInvalidScopesCountAsync(invalidScopeRequests);
    }

    [Theory]
    [InlineData(ProcessStatus.Idle)]
    [InlineData(ProcessStatus.Processing)]
    public async Task Post_SupportedProcessStatus_IsAccepted(ProcessStatus processStatus)
    {
        string requestUri = $"{BasePath}?appId=tdd/endring-av-navn";
        HttpClient client = GetTestClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            PrincipalUtil.GetToken(3, 1337, 3)
        );
        Instance instance = new()
        {
            InstanceOwner = new InstanceOwner { PartyId = "1337" },
            Process = new ProcessState { Status = processStatus },
        };

        HttpResponseMessage response = await client.PostAsync(
            requestUri,
            JsonContent.Create(instance, new MediaTypeHeaderValue("application/json"))
        );

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Instance createdInstance = await response.Content.ReadFromJsonAsync<Instance>();
        Assert.Equal(processStatus, createdInstance.Process.Status);
    }

    [Theory]
    [InlineData("IDLE", ProcessStatus.Idle)]
    [InlineData("Processing", ProcessStatus.Processing)]
    public async Task Post_ProcessStatusInNonCanonicalCasing_IsNormalized(
        string suppliedStatus,
        ProcessStatus expectedStatus
    )
    {
        string requestUri = $"{BasePath}?appId=tdd/endring-av-navn";
        HttpClient client = GetTestClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            PrincipalUtil.GetToken(3, 1337, 3)
        );
        StringContent content = new(
            $$$"""{"instanceOwner":{"partyId":"1337"},"process":{"status":"{{{suppliedStatus}}}"}}""",
            Encoding.UTF8,
            "application/json"
        );

        HttpResponseMessage response = await client.PostAsync(requestUri, content);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Instance createdInstance = await response.Content.ReadFromJsonAsync<Instance>();
        Assert.Equal(expectedStatus, createdInstance.Process.Status);
    }

    [Fact]
    public async Task Post_WithPresentationTexts_StoresNonEmptyTexts()
    {
        string requestUri = $"{BasePath}?appId=tdd/endring-av-navn";
        InstanceInternal createdInstance = null;
        Mock<IInstanceRepository> repositoryMock = new();
        repositoryMock
            .Setup(r =>
                r.Create(
                    It.IsAny<InstanceInternal>(),
                    It.IsAny<CancellationToken>(),
                    It.IsAny<int>()
                )
            )
            .ReturnsAsync(
                (InstanceInternal toCreate, CancellationToken _, int _) =>
                {
                    toCreate.Id = Guid.NewGuid();
                    toCreate.Versions = new StorageVersions(1, 1);
                    createdInstance = toCreate;
                    return toCreate;
                }
            );
        HttpClient client = GetTestClient(repositoryMock);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            PrincipalUtil.GetToken(3, 1337, 3)
        );
        Instance instance = new()
        {
            InstanceOwner = new InstanceOwner { PartyId = "1337" },
            PresentationTexts = new Dictionary<string, string>
            {
                ["name"] = "Ola Olsen",
                ["empty"] = string.Empty,
                ["missing"] = null,
            },
        };

        HttpResponseMessage response = await client.PostAsync(
            requestUri,
            JsonContent.Create(instance, new MediaTypeHeaderValue("application/json"))
        );

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Dictionary<string, string> expected = new() { ["name"] = "Ola Olsen" };
        Assert.Equal(expected, createdInstance.PresentationTexts);
        Instance responseInstance = JsonConvert.DeserializeObject<Instance>(
            await response.Content.ReadAsStringAsync()
        );
        Assert.Equal(expected, responseInstance.PresentationTexts);
    }

    /// <summary>
    /// The status is passed as a raw JSON literal so the numeric forms a string enum would otherwise
    /// accept can be exercised alongside the undeclared string ones.
    /// </summary>
    [Theory]
    [InlineData("\"future-status\"")]
    [InlineData("\"archived\"")]
    [InlineData("0")]
    [InlineData("99")]
    [InlineData("\"0\"")]
    public async Task Post_UnsupportedProcessStatus_ReturnsBadRequestBeforeCreation(
        string processStatusJson
    )
    {
        string requestUri = $"{BasePath}?appId=tdd/endring-av-navn";
        Mock<IInstanceRepository> repository = new(MockBehavior.Strict);
        HttpClient client = GetTestClient(repository);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            PrincipalUtil.GetToken(3, 1337, 3)
        );
        StringContent content = new(
            $$$"""{"instanceOwner":{"partyId":"1337"},"process":{"status":{{{processStatusJson}}}}}""",
            Encoding.UTF8,
            "application/json"
        );

        HttpResponseMessage response = await client.PostAsync(requestUri, content);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        repository.VerifyNoOtherCalls();
    }

    /// <summary>
    /// Test case: Registering the party with the parties-with-instances client fails after
    /// the instance is created, hitting the catch-all that deletes the instance again.
    /// Expected: 500 without success version headers, and the created instance is deleted.
    /// </summary>
    [Fact]
    public async Task Post_SetHasAltinn3InstancesThrows_DeletesInstanceAndOmitsVersionHeaders()
    {
        // Arrange
        string appId = "tdd/endring-av-navn";
        string requestUri = $"{BasePath}?appId={appId}";

        Mock<IInstanceRepository> repositoryMock = new();
        repositoryMock
            .Setup(r =>
                r.Create(
                    It.IsAny<InstanceInternal>(),
                    It.IsAny<CancellationToken>(),
                    It.IsAny<int>()
                )
            )
            .ReturnsAsync(
                (InstanceInternal toCreate, CancellationToken _, int _) =>
                {
                    if (toCreate.Id == Guid.Empty)
                    {
                        toCreate.Id = Guid.NewGuid();
                    }

                    toCreate.Versions = new StorageVersions(1, 1);
                    return toCreate;
                }
            );
        repositoryMock
            .Setup(r => r.Delete(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        Mock<IPartiesWithInstancesClient> partiesWithInstancesClient = new();
        partiesWithInstancesClient
            .Setup(c => c.SetHasAltinn3Instances(It.IsAny<int>()))
            .ThrowsAsync(new InvalidOperationException("parties registration failed"));

        HttpClient client = GetTestClient(
            repositoryMock,
            partiesWithInstancesClient: partiesWithInstancesClient
        );
        string token = PrincipalUtil.GetToken(3, 1337, 3);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        Instance instance = new() { InstanceOwner = new InstanceOwner { PartyId = "1337" } };

        // Act
        HttpResponseMessage response = await client.PostAsync(
            requestUri,
            JsonContent.Create(instance, new MediaTypeHeaderValue("application/json"))
        );

        // Assert
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.False(response.Headers.Contains(StorageHeaders.InstanceVersion));
        Assert.False(response.Headers.Contains(StorageHeaders.ProcessStateVersion));
        repositoryMock.Verify(
            r => r.Delete(It.IsAny<Guid>(), It.IsAny<CancellationToken>()),
            Times.Once
        );
    }

    /// <summary>
    /// Test case: User has to low authentication level.
    /// Expected: Returns status forbidden.
    /// </summary>
    [Fact]
    public async Task Delete_UserHasTooLowAuthLv_ReturnsStatusForbidden()
    {
        // Arrange
        int instanceOwnerId = 1337;
        string instanceGuid = "7e6cc8e2-6cd4-4ad4-9ce8-c37a767677b5";

        string requestUri = $"{BasePath}/{instanceOwnerId}/{instanceGuid}";

        HttpClient client = GetTestClient();
        string token = PrincipalUtil.GetToken(3, 1337, 0);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        // Act
        HttpResponseMessage response = await client.DeleteAsync(requestUri);

        // Assert
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    /// <summary>
    /// Test case: User tries to delete a element it is not authorized to delete
    /// Expected: Returns status forbidden.
    /// </summary>
    [Fact]
    public async Task Delete_ResponseIsDeny_ReturnsStatusForbidden()
    {
        // Arrange
        int instanceOwnerId = 1337;
        string instanceGuid = "7e6cc8e2-6cd4-4ad4-9ce8-c37a767677b5";

        string requestUri = $"{BasePath}/{instanceOwnerId}/{instanceGuid}";

        HttpClient client = GetTestClient();
        string token = PrincipalUtil.GetToken(1, 1337, 3);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        // Act
        HttpResponseMessage response = await client.DeleteAsync(requestUri);

        // Assert
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    /// <summary>
    /// Test case: App owner tries to hard delete an instance
    /// Expected: Returns success and deleted instance
    /// </summary>
    [Fact]
    public async Task Delete_OrgHardDeletesInstance_ReturnedInstanceHasStatusBothSoftAndHardDeleted()
    {
        // Arrange
        int instanceOwnerId = 1337;
        string instanceGuid = "7e6cc8e2-6cd4-4ad4-9ce8-c37a767677b5";

        string requestUri = $"{BasePath}/{instanceOwnerId}/{instanceGuid}?hard=true";

        HttpClient client = GetTestClient();
        string token = PrincipalUtil.GetOrgToken("tdd");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        // Act
        HttpResponseMessage response = await client.DeleteAsync(requestUri);

        string json = await response.Content.ReadAsStringAsync();
        Instance deletedInstance = JsonConvert.DeserializeObject<Instance>(json);

        // Assert
        Assert.NotNull(deletedInstance.Status.HardDeleted);
        Assert.NotNull(deletedInstance.Status.SoftDeleted);
        Assert.Equal(deletedInstance.Status.HardDeleted, deletedInstance.Status.SoftDeleted);
    }

    [Fact]
    public async Task Delete_With_SyncAdapterScope_Ok()
    {
        // Arrange
        int instanceOwnerPartyId = 1337;
        string instanceGuid = "377efa97-80ee-4cc6-8d48-09de12cc273d";
        string requestUri = $"{BasePath}/{instanceOwnerPartyId}/{instanceGuid}?hard=true";

        HttpClient client = GetTestClient();
        string token = PrincipalUtil.GetOrgToken(
            "foo",
            scope: "altinn:storage/instances.syncadapter"
        );
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        // Act
        _requestTracker.Clear();
        HttpResponseMessage response = await client.DeleteAsync(requestUri);

        string json = await response.Content.ReadAsStringAsync();
        Instance deletedInstance = JsonConvert.DeserializeObject<Instance>(json);

        // Assert
        Assert.Equal(
            0,
            _requestTracker.GetRequestCount(
                "GetDecisionForRequest1337/377efa97-80ee-4cc6-8d48-09de12cc273d"
            )
        ); // We should not be hitting the PDP as sync adapter
        Assert.NotNull(deletedInstance.Status.HardDeleted);
        Assert.NotNull(deletedInstance.Status.SoftDeleted);
        Assert.Equal(deletedInstance.Status.HardDeleted, deletedInstance.Status.SoftDeleted);
    }

    /// <summary>
    /// Test case: End user system tries to soft delete an instance
    /// Expected: Returns success and deleted instance
    /// </summary>
    [Fact]
    public async Task Delete_EndUserSoftDeletesInstance_ReturnedInstanceHasStatusOnlySoftDeleted()
    {
        // Arrange
        int instanceOwnerId = 1337;
        string instanceGuid = "7e6cc8e2-6cd4-4ad4-9ce8-c37a767677b5";

        string requestUri = $"{BasePath}/{instanceOwnerId}/{instanceGuid}";

        HttpClient client = GetTestClient();
        string token = PrincipalUtil.GetToken(1337, 1337);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        // Act
        HttpResponseMessage response = await client.DeleteAsync(requestUri);

        string json = await response.Content.ReadAsStringAsync();
        Instance deletedInstance = JsonConvert.DeserializeObject<Instance>(json);

        // Assert
        Assert.Null(deletedInstance.Status.HardDeleted);
        Assert.NotNull(deletedInstance.Status.SoftDeleted);
    }

    /// <summary>
    /// Test case: End user system tries to soft delete an instance, but GetApplicationOrErrorAsync throws an exception
    /// Expected: Returns status internal server error.
    /// </summary>
    [Fact]
    public async Task Delete_EndUserSoftDeletesInstance_GetApplicationOrErrorAsyncThrowsException_ReturnsStatusInternalServerError()
    {
        // Arrange
        int instanceOwnerId = 1337;
        string instanceGuid = "7e6cc8e2-6cd4-4ad4-9ce8-c37a767677b5";

        string requestUri = $"{BasePath}/{instanceOwnerId}/{instanceGuid}";

        Mock<IApplicationService> applicationService = new();
        applicationService
            .Setup(x => x.GetApplicationOrErrorAsync(It.IsAny<string>()))
            .ReturnsAsync(
                (null, new ProblemDetails { Status = 500, Detail = "Something went wrong" })
            );

        HttpClient client = GetTestClient(applicationService: applicationService);
        string token = PrincipalUtil.GetToken(1337, 1337);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        // Act
        HttpResponseMessage response = await client.DeleteAsync(requestUri);

        // Assert
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
    }

    /// <summary>
    /// Test case: End user system tries to soft delete an instance, but GetApplicationOrErrorAsync returns app info error
    /// Expected: Returns status Not Found.
    /// </summary>
    [Fact]
    public async Task Delete_EndUserSoftDeletesInstance_GetApplicationOrErrorAsyncReturnsErrorNotFound_ReturnsStatusNotFound()
    {
        // Arrange
        int instanceOwnerId = 1337;
        string instanceGuid = "7e6cc8e2-6cd4-4ad4-9ce8-c37a767677b5";

        string requestUri = $"{BasePath}/{instanceOwnerId}/{instanceGuid}";

        Mock<IApplicationService> applicationService = new();
        applicationService
            .Setup(x => x.GetApplicationOrErrorAsync(It.IsAny<string>()))
            .ReturnsAsync((null, InstanceProblems.ApplicationNotFound("ttd/app")));

        HttpClient client = GetTestClient(applicationService: applicationService);
        string token = PrincipalUtil.GetToken(1337, 1337);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        // Act
        HttpResponseMessage response = await client.DeleteAsync(requestUri);
        ProblemDetails problem = await response.Content.ReadFromJsonAsync<ProblemDetails>();

        // Assert
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("application_not_found", problem.Type);
        Assert.Equal("Cannot find application ttd/app in storage", problem.Detail);
    }

    /// <summary>
    /// Test case: End user system tries to soft/hard delete an instance that is prevented from being deleted by PreventInstanceDeletionForDays
    /// Expected: Returns status forbidden.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Delete_EndUserSoftDeletesInstancePreventedFromDeletion_ReturnsStatusForbidden(
        bool hard
    )
    {
        // Arrange
        int instanceOwnerId = 1337;
        string instanceGuid = "3f7fcd91-114e-4da1-95b6-72115f34945c";
        string requestUri = $"{BasePath}/{instanceOwnerId}/{instanceGuid}";

        if (hard)
        {
            requestUri += "?hard=true";
        }

        var archived = DateTime.Parse("2024-04-29T13:53:06.117891Z");
        int daysSinceArchived = (int)(DateTime.UtcNow - archived).TotalDays;

        Application application = new() { PreventInstanceDeletionForDays = daysSinceArchived + 10 }; // Prevent deletion for longer than the instance has been archived
        Mock<IApplicationService> applicationServiceMock = new();
        applicationServiceMock
            .Setup(x => x.GetApplicationOrErrorAsync(It.IsAny<string>()))
            .ReturnsAsync((application, null));

        HttpClient client = GetTestClient(applicationService: applicationServiceMock);
        string token = PrincipalUtil.GetToken(1337, 1337);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        // Act
        HttpResponseMessage response = await client.DeleteAsync(requestUri);
        string responseMessage = await response.Content.ReadAsStringAsync();

        // Assert
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Contains(
            "Instance cannot be deleted yet due to application restrictions.",
            responseMessage
        );
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Contains("instance_deletion_prevented", responseMessage);
    }

    /// <summary>
    /// Test case: End user system tries to soft delete an instance that is prevented from being deleted by PreventInstanceDeletionForDays, but the instance is not archived
    /// Expected: Returns success and deleted instance
    /// </summary>
    [Fact]
    public async Task Delete_EndUserSoftDeletesInstancePreventedFromDeletion_InstanceNotArchived_ReturnsSuccess()
    {
        // Arrange
        int instanceOwnerId = 1337;
        string instanceGuid = "7e6cc8e2-6cd4-4ad4-9ce8-c37a767677b5";
        string requestUri = $"{BasePath}/{instanceOwnerId}/{instanceGuid}";

        Application application = new() { PreventInstanceDeletionForDays = 30 };
        Mock<IApplicationService> applicationServiceMock = new();
        applicationServiceMock
            .Setup(x => x.GetApplicationOrErrorAsync(It.IsAny<string>()))
            .ReturnsAsync((application, null));

        Instance instance = new()
        {
            Status = new InstanceStatus(),
            AppId = "org123/app456",
            Id = "org123/app456",
            InstanceOwner = new InstanceOwner { PartyId = "1337" },
        };

        HttpClient client = GetTestClient(applicationService: applicationServiceMock);
        string token = PrincipalUtil.GetToken(1337, 1337);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        // Act
        HttpResponseMessage response = await client.DeleteAsync(requestUri);
        string json = await response.Content.ReadAsStringAsync();
        Instance deletedInstance = JsonConvert.DeserializeObject<Instance>(json);

        // Assert
        Assert.NotNull(deletedInstance.Status.SoftDeleted);
    }

    /// <summary>
    /// Test case: End user system tries to hard delete an instance that is prevented from being deleted by PreventInstanceDeletionForDays, but the instance is not archived
    /// Expected: Returns success and deleted instance
    /// </summary>
    [Fact]
    public async Task Delete_EndUserHardDeletesInstancePreventedFromDeletion_InstanceNotArchived_ReturnsSuccess()
    {
        // Arrange
        int instanceOwnerId = 1337;
        string instanceGuid = "7e6cc8e2-6cd4-4ad4-9ce8-c37a767677b5";
        string requestUri = $"{BasePath}/{instanceOwnerId}/{instanceGuid}";

        requestUri += "?hard=true";

        Application application = new() { PreventInstanceDeletionForDays = 30 };
        Mock<IApplicationService> applicationServiceMock = new();
        applicationServiceMock
            .Setup(x => x.GetApplicationOrErrorAsync(It.IsAny<string>()))
            .ReturnsAsync((application, null));

        Instance instance = new()
        {
            Status = new InstanceStatus(),
            AppId = "org123/app456",
            Id = "org123/app456",
            InstanceOwner = new InstanceOwner { PartyId = "1337" },
        };

        HttpClient client = GetTestClient(applicationService: applicationServiceMock);
        string token = PrincipalUtil.GetToken(1337, 1337);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        // Act
        HttpResponseMessage response = await client.DeleteAsync(requestUri);
        string json = await response.Content.ReadAsStringAsync();
        Instance deletedInstance = JsonConvert.DeserializeObject<Instance>(json);

        // Assert
        Assert.NotNull(deletedInstance.Status.HardDeleted);
        Assert.NotNull(deletedInstance.Status.SoftDeleted);
        Assert.Equal(deletedInstance.Status.HardDeleted, deletedInstance.Status.SoftDeleted);
    }

    /// <summary>
    /// Test case: Org user requests to get multiple instances from one of their apps.
    /// Expected: List of instances is returned.
    /// </summary>
    [Fact]
    public async Task GetMany_OrgRequestsAllAppInstances_Ok()
    {
        // Arrange
        string requestUri = $"{BasePath}?appId=ttd/complete-test";

        HttpClient client = GetTestClient();
        string token = PrincipalUtil.GetOrgToken(
            "ttd",
            scope: "altinn:serviceowner/instances.read"
        );
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        int expectedNoInstances = 4;

        // Act
        HttpResponseMessage response = await client.GetAsync(requestUri);
        string json = await response.Content.ReadAsStringAsync();
        QueryResponse<Instance> queryResponse = JsonConvert.DeserializeObject<
            QueryResponse<Instance>
        >(json);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(expectedNoInstances, queryResponse.Count);
    }

    /// <summary>
    /// Test case: Org user requests to get multiple instances from one of their apps.
    /// Expected: List of instances is returned.
    /// </summary>
    [Fact]
    public async Task GetMany_OrgRequestsAllAppInstancesAlternativeScope_Ok()
    {
        // Arrange
        string requestUri = $"{BasePath}?appId=ttd/complete-test";

        HttpClient client = GetTestClient();
        string token = PrincipalUtil.GetOrgToken(
            "ttd",
            scope: "altinn:serviceowner/instances.read"
        );
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        int expectedNoInstances = 4;

        // Act
        HttpResponseMessage response = await client.GetAsync(requestUri);
        string json = await response.Content.ReadAsStringAsync();
        QueryResponse<Instance> queryResponse = JsonConvert.DeserializeObject<
            QueryResponse<Instance>
        >(json);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(expectedNoInstances, queryResponse.Count);
    }

    /// <summary>
    /// Test case: Org user requests to get all instances linked to their org.
    /// Expected: List of instances is returned.
    /// </summary>
    [Theory]
    [InlineData("", 1L)]
    [InlineData("altinn:serviceowner/instances.read", null)]
    public async Task GetMany_OrgRequestsAllInstances_Ok(string scope, long? invalidScopeRequests)
    {
        // Arrange
        string requestUri = $"{BasePath}?org=ttd";

        HttpClient client = GetTestClient();
        string token = PrincipalUtil.GetOrgToken("ttd", scope: scope);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        int expectedNoInstances = 14;

        // Act
        HttpResponseMessage response = await client.GetAsync(requestUri);
        string json = await response.Content.ReadAsStringAsync();
        QueryResponse<Instance> queryResponse = JsonConvert.DeserializeObject<
            QueryResponse<Instance>
        >(json);

        // Assert
        if (scope != string.Empty)
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(expectedNoInstances, queryResponse.Count);
        }

        await _testTelemetry.AssertRequestsWithInvalidScopesCountAsync(invalidScopeRequests);
    }

    /// <summary>
    /// Test case: An org/service owner requests instances for a different org, triggering a cross-org
    /// PDP decision, and the authorization service throws while getting the decision.
    /// Expected: The exception is logged (with the org included) and rethrown, resulting in a 500 response.
    /// </summary>
    [Fact]
    public async Task GetMany_CrossOrgAccess_GetDecisionThrows_LogsErrorAndReturnsInternalServerError()
    {
        // Arrange
        // Caller is authenticated as "ttd" but queries an app belonging to "tdd", forcing a cross-org
        // PDP decision through AuthorizeCrossOrgAccess.
        string requestUri = $"{BasePath}?appId=tdd/endring-av-navn";

        Exception thrownException = new("PDP is unavailable");

        Mock<IPDP> pdpMock = new();
        pdpMock
            .Setup(pdp =>
                pdp.GetDecisionForRequest(
                    It.IsAny<XacmlJsonRequestRoot>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ThrowsAsync(thrownException);

        Mock<ILogger<InstancesController>> loggerMock = new();

        HttpClient client = GetTestClient(pdpMock: pdpMock, loggerMock: loggerMock);
        string token = PrincipalUtil.GetOrgToken(
            "ttd",
            scope: "altinn:serviceowner/instances.read"
        );
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        // Act
        HttpResponseMessage response = await client.GetAsync(requestUri);

        // Assert
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);

        pdpMock.Verify(
            pdp =>
                pdp.GetDecisionForRequest(
                    It.IsAny<XacmlJsonRequestRoot>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );

        loggerMock.Verify(
            logger =>
                logger.Log(
                    LogLevel.Error,
                    It.IsAny<EventId>(),
                    It.Is<It.IsAnyType>(
                        (v, t) =>
                            v.ToString()
                                .Contains(
                                    "Something went wrong during GetDecisionForRequest for org"
                                )
                    ),
                    thrownException,
                    It.IsAny<Func<It.IsAnyType, Exception, string>>()
                ),
            Times.Once
        );
    }

    /// <summary>
    /// Test case: User requests to get multiple instances from a single instanceOwner - themselves.
    /// Expected: List of instances is returned.
    /// </summary>
    [Fact]
    public async Task GetMany_PartyRequestsOwnInstances_Ok()
    {
        // Arrange
        string requestUri = $"{BasePath}?instanceOwner.partyId=1600";

        HttpClient client = GetTestClient();
        string token = PrincipalUtil.GetToken(10016, 1600, 4);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        int expectedNoInstances = 9;

        // Act
        HttpResponseMessage response = await client.GetAsync(requestUri);
        string json = await response.Content.ReadAsStringAsync();
        QueryResponse<Instance> queryResponse = JsonConvert.DeserializeObject<
            QueryResponse<Instance>
        >(json);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(expectedNoInstances, queryResponse.Count);
    }

    /// <summary>
    /// Test case: A system user requests all instances from a specific instance owner that they have access to.
    /// Expected: List of instances is returned.
    /// </summary>
    [Fact]
    public async Task GetMany_SystemUserRequestsInstances_SystemUserHasAccess_Ok()
    {
        // Arrange
        string requestUri = $"{BasePath}?instanceOwner.partyId=1337";

        HttpClient client = GetTestClient();
        string token = PrincipalUtil.GetSystemUserToken(SystemUserId, "725736800");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        int expectedNoInstances = 38;

        // Act
        HttpResponseMessage response = await client.GetAsync(requestUri);
        string json = await response.Content.ReadAsStringAsync();
        QueryResponse<Instance> queryResponse = JsonConvert.DeserializeObject<
            QueryResponse<Instance>
        >(json);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(expectedNoInstances, queryResponse.Count);
    }

    /// <summary>
    /// Test case: A system user (always authentication level 3) creates and reads an instance of an app whose
    /// policy requires level 4. The policy either relaxes the requirement to level 3 for system users
    /// (urn:altinn:minimum-authenticationlevel-systemuser) or not.
    /// Expected: Permitted only when the policy has the system user obligation.
    /// </summary>
    [Theory]
    [InlineData("authlevel-4-systemuser", true)]
    [InlineData("authlevel-4", false)]
    public async Task SystemUser_PolicyRequiresAuthLv4_PermittedOnlyWithSystemUserObligation(
        string app,
        bool permitted
    )
    {
        // Arrange
        HttpClient client = GetTestClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            PrincipalUtil.GetSystemUserToken(SystemUserId, "725736800")
        );

        // Act
        HttpResponseMessage postResponse = await PostAuthLevel4Instance(client, app);
        HttpResponseMessage getResponse = await client.GetAsync(AuthLevel4InstanceUri(app));

        // Assert
        Assert.Equal(
            permitted ? HttpStatusCode.Created : HttpStatusCode.Forbidden,
            postResponse.StatusCode
        );
        Assert.Equal(
            permitted ? HttpStatusCode.OK : HttpStatusCode.Forbidden,
            getResponse.StatusCode
        );
    }

    /// <summary>
    /// Test case: An end user creates and reads an instance of an app whose policy requires level 4. The
    /// system user obligation does not apply to end users.
    /// Expected: Permitted only at authentication level 4, with or without the system user obligation.
    /// </summary>
    [Theory]
    [InlineData("authlevel-4", 3, false)]
    [InlineData("authlevel-4", 4, true)]
    [InlineData("authlevel-4-systemuser", 3, false)]
    [InlineData("authlevel-4-systemuser", 4, true)]
    public async Task User_PolicyRequiresAuthLv4_PermittedOnlyAtAuthLv4(
        string app,
        int authenticationLevel,
        bool permitted
    )
    {
        // Arrange
        HttpClient client = GetTestClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            PrincipalUtil.GetToken(3, 1337, authenticationLevel)
        );

        // Act
        HttpResponseMessage postResponse = await PostAuthLevel4Instance(client, app);
        HttpResponseMessage getResponse = await client.GetAsync(AuthLevel4InstanceUri(app));

        // Assert
        Assert.Equal(
            permitted ? HttpStatusCode.Created : HttpStatusCode.Forbidden,
            postResponse.StatusCode
        );
        Assert.Equal(
            permitted ? HttpStatusCode.OK : HttpStatusCode.Forbidden,
            getResponse.StatusCode
        );
    }

    /// <summary>
    /// Test case: The authorization_details claim lacks the type urn:altinn:systemuser, so PEP does not treat
    /// the caller as a system user and the system user obligation does not apply.
    /// Expected: Returns status forbidden even though the policy relaxes the level for system users.
    /// </summary>
    [Fact]
    public async Task Get_SystemUserTokenWithoutType_IsNotASystemUser_ReturnsStatusForbidden()
    {
        // Arrange
        HttpClient client = GetTestClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            PrincipalUtil.GetSystemUserToken(SystemUserId, "725736800", includeType: false)
        );

        // Act
        HttpResponseMessage response = await client.GetAsync(
            AuthLevel4InstanceUri("authlevel-4-systemuser")
        );

        // Assert
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    private static Task<HttpResponseMessage> PostAuthLevel4Instance(HttpClient client, string app)
    {
        return client.PostAsync(
            $"{BasePath}?appId=tdd/{app}",
            JsonContent.Create(
                new Instance { InstanceOwner = new InstanceOwner { PartyId = "1337" } },
                new MediaTypeHeaderValue("application/json")
            )
        );
    }

    /// <summary>
    /// The instance of each tdd/authlevel-4* test app in data/postgresdata/instances, owned by party 1000001.
    /// </summary>
    private static string AuthLevel4InstanceUri(string app)
    {
        string instanceGuid = app switch
        {
            "authlevel-4" => "1a4f2e6c-0d3b-4c8e-9f21-5b7a8c9d0e01",
            "authlevel-4-systemuser" => "1a4f2e6c-0d3b-4c8e-9f21-5b7a8c9d0e02",
            _ => throw new ArgumentOutOfRangeException(nameof(app)),
        };
        return $"{BasePath}/1000001/{instanceGuid}";
    }

    /// <summary>
    /// Test case: User requests to get multiple instances from a single instanceOwner they represent.
    /// Expected: List of instances is returned after unathorized instances are removed.
    /// </summary>
    [Fact]
    public async Task GetMany_UserRequestsAnotherPartiesInstances_Ok()
    {
        // Arrange
        string requestUri = $"{BasePath}?instanceOwner.partyId=1600";

        HttpClient client = GetTestClient();
        string token = PrincipalUtil.GetToken(3, 1337);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        int expectedNoInstances = 3;

        // Act
        HttpResponseMessage response = await client.GetAsync(requestUri);
        string json = await response.Content.ReadAsStringAsync();
        QueryResponse<Instance> queryResponse = JsonConvert.DeserializeObject<
            QueryResponse<Instance>
        >(json);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(expectedNoInstances, queryResponse.Count);
    }

    [Fact]
    public async Task GetMany_DomainQuery_AuthorizesThenMapsAndShapesExactPublicInstanceJson()
    {
        Guid instanceId = Guid.NewGuid();
        Guid visibleDataId = Guid.NewGuid();
        Guid deletedDataId = Guid.NewGuid();
        InstanceInternal authorizedInstance = new()
        {
            Id = instanceId,
            InstanceOwner = new InstanceOwner { PartyId = "1337" },
            AppId = "ttd/domain-query",
            Org = "ttd",
            Status = new InstanceStatus(),
            Created = new DateTime(2026, 7, 11, 10, 30, 0, DateTimeKind.Utc),
            CreatedBy = "12345",
            LastChanged = new DateTime(2026, 7, 11, 11, 45, 0, DateTimeKind.Utc),
            LastChangedBy = "12345",
            DataValues = new Dictionary<string, string> { ["nested"] = "preserved" },
            Data =
            [
                new DataElementInternal
                {
                    Id = visibleDataId,
                    InstanceGuid = instanceId,
                    DataType = "model",
                    Filename = "payload.json",
                    ContentType = "application/json",
                    Size = 42,
                    Tags = ["visible"],
                    BlobVersionId = "visible-content-version",
                },
                new DataElementInternal
                {
                    Id = deletedDataId,
                    InstanceGuid = instanceId,
                    DataType = "attachment",
                    DeleteStatus = new DeleteStatus { IsHardDeleted = true },
                    BlobVersionId = "must-not-leak-either",
                },
            ],
        };
        InstanceInternal deniedInstance = new()
        {
            Id = new Guid("b45ea5db-6dd4-4476-b774-bdb2a09da7ea"),
            InstanceOwner = new InstanceOwner { PartyId = "1337" },
            AppId = "ttd/domain-query",
            Org = "ttd",
            Status = new InstanceStatus(),
            Data = [],
        };
        Mock<IInstanceRepository> repository = new();
        repository
            .Setup(instanceRepository =>
                instanceRepository.GetInstancesFromQuery(
                    It.Is<InstanceQueryParameters>(query =>
                        query.InstanceOwnerPartyId == 1337
                        && query.IsHardDeleted == false
                        && query.SortBy == "desc:lastChanged"
                        && query.MainVersionInclude == 3
                        && query.Size == 100
                        && query.ContinuationToken == "current/token"
                    ),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(
                new InstanceQueryResult
                {
                    ContinuationToken = "next/token",
                    Instances = [authorizedInstance, deniedInstance],
                }
            );
        Mock<IPDP> pdp = new Mock<IPDP>().SetupDecisions(question =>
            question.InstanceGuid == authorizedInstance.Id
                ? PdpMockExtensions.Permit
                : PdpMockExtensions.Deny
        );
        HttpClient client = GetTestClient(repository, pdpMock: pdp);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            PrincipalUtil.GetToken(3, 1337)
        );

        HttpResponseMessage response = await client.GetAsync(
            $"{BasePath}?instanceOwner.partyId=1337&continuationToken=current%2Ftoken"
        );
        JObject json = JObject.Parse(await response.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, json.Value<int>("count"));
        Assert.Contains("continuationToken=current%2Ftoken", json.Value<string>("self"));
        Assert.Equal(
            "next/token",
            HttpUtility.UrlDecode(
                HttpUtility.ParseQueryString(new Uri(json.Value<string>("next")).Query)[
                    "continuationToken"
                ]
            )
        );
        JToken publicInstance = Assert.Single((JArray)json["instances"]);
        Instance expected = new()
        {
            Id = $"1337/{instanceId}",
            InstanceOwner = authorizedInstance.InstanceOwner,
            AppId = "ttd/domain-query",
            Org = "ttd",
            Status = authorizedInstance.Status,
            Created = authorizedInstance.Created,
            CreatedBy = "12345",
            LastChanged = authorizedInstance.LastChanged,
            LastChangedBy = "12345",
            DataValues = new Dictionary<string, string> { ["nested"] = "preserved" },
            Data =
            [
                new DataElement
                {
                    Id = visibleDataId.ToString(),
                    InstanceGuid = instanceId.ToString(),
                    DataType = "model",
                    Filename = "payload.json",
                    ContentType = "application/json",
                    Size = 42,
                    BlobVersionId = "visible-content-version",
                    Tags = ["visible"],
                },
            ],
        };
        expected.SetPlatformSelfLinks("at22.altinn.cloud/storage/api/v1/");
        Assert.True(
            JToken.DeepEquals(JToken.Parse(JsonConvert.SerializeObject(expected)), publicInstance)
        );
        Assert.Equal($"1337/{instanceId}", publicInstance.Value<string>("id"));
        Assert.Equal("preserved", publicInstance["dataValues"].Value<string>("nested"));
        Assert.DoesNotContain(
            "must-not-leak-either",
            publicInstance.ToString(),
            StringComparison.Ordinal
        );
        Assert.Equal(2, authorizedInstance.Data.Count);
        repository.VerifyAll();
        pdp.VerifyAsked(question => question.InstanceGuid == deniedInstance.Id, Times.Once());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GetMany_AuthorizationBypass_PreservesHardDeletedDataInPublicResponse(
        bool syncAdapter
    )
    {
        Guid instanceId = Guid.NewGuid();
        Guid hardDeletedDataId = Guid.NewGuid();
        InstanceInternal instance = new()
        {
            Id = instanceId,
            InstanceOwner = new InstanceOwner { PartyId = "1337" },
            AppId = "ttd/domain-query",
            Org = "ttd",
            Status = new InstanceStatus(),
            Data =
            [
                new DataElementInternal
                {
                    Id = hardDeletedDataId,
                    InstanceGuid = instanceId,
                    DataType = "attachment",
                    DeleteStatus = new DeleteStatus
                    {
                        IsHardDeleted = true,
                        HardDeleted = new DateTime(2026, 7, 11, 12, 0, 0, DateTimeKind.Utc),
                    },
                },
            ],
        };
        Mock<IInstanceRepository> repository = new();
        repository
            .Setup(instanceRepository =>
                instanceRepository.GetInstancesFromQuery(
                    It.Is<InstanceQueryParameters>(query => query.AppId == "ttd/domain-query"),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(new InstanceQueryResult { Instances = [instance] });
        Mock<IPDP> pdp = new();

        HttpClient client = GetTestClient(repository, pdpMock: pdp);
        string token = syncAdapter
            ? PrincipalUtil.GetOrgToken("digdir", scope: "altinn:storage/instances.syncadapter")
            : PrincipalUtil.GetToken(3, 1337, scopes: ["altinn:serviceowner/instances.read"]);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        string requestUri = syncAdapter
            ? $"{BasePath}?appId=ttd/domain-query"
            : $"{BasePath}?appId=ttd/domain-query&instanceOwner.partyId=1337";
        HttpResponseMessage response = await client.GetAsync(requestUri);
        string responseContent = await response.Content.ReadAsStringAsync();

        Assert.True(response.StatusCode == HttpStatusCode.OK, responseContent);
        JObject json = JObject.Parse(responseContent);
        JToken responseInstance = Assert.Single((JArray)json["instances"]);
        JToken responseData = Assert.Single((JArray)responseInstance["data"]);
        Assert.Equal($"1337/{instanceId}", responseInstance.Value<string>("id"));
        Assert.Equal(hardDeletedDataId.ToString(), responseData.Value<string>("id"));
        Assert.True(responseData["deleteStatus"].Value<bool>("isHardDeleted"));
        Assert.NotNull(responseData["selfLinks"].Value<string>("platform"));
        pdp.VerifyNotAsked();
        repository.VerifyAll();
    }

    [Fact]
    public async Task GetMany_DomainQueryRepositoryError_PreservesInternalServerError()
    {
        Mock<IInstanceRepository> repository = new();
        repository
            .Setup(instanceRepository =>
                instanceRepository.GetInstancesFromQuery(
                    It.IsAny<InstanceQueryParameters>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(new InstanceQueryResult { Exception = "query failed" });
        HttpClient client = GetTestClient(repository);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            PrincipalUtil.GetToken(3, 1337)
        );

        HttpResponseMessage response = await client.GetAsync(
            $"{BasePath}?instanceOwner.partyId=1337"
        );

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Contains("query failed", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task GetMany_DomainQueryCanceledResult_Preserves499Status()
    {
        using CancellationTokenSource cancellationSource = new();
        cancellationSource.Cancel();
        Mock<IInstanceRepository> repository = new();
        repository
            .Setup(instanceRepository =>
                instanceRepository.GetInstancesFromQuery(
                    It.IsAny<InstanceQueryParameters>(),
                    cancellationSource.Token
                )
            )
            .ReturnsAsync(new InstanceQueryResult { Exception = "request cancelled" });
        DefaultHttpContext httpContext = new() { User = PrincipalUtil.GetPrincipal(3, 1337) };
        InstancesController controller = new(
            repository.Object,
            Mock.Of<IPartiesWithInstancesClient>(),
            Mock.Of<ILogger<InstancesController>>(),
            AuthorizationServiceFactory.Create(new Mock<IPDP>(), repository, httpContext),
            Mock.Of<IInstanceEventService>(),
            Mock.Of<IRegisterService>(),
            Mock.Of<IApplicationService>(),
            Options.Create(new Altinn.Platform.Storage.Configuration.GeneralSettings()),
            Mock.Of<IProcessAuthorizer>()
        )
        {
            ControllerContext = new ControllerContext { HttpContext = httpContext },
        };

        ActionResult<QueryResponse<Instance>> action = await controller.GetInstances(
            new InstanceQueryParameters { InstanceOwnerPartyId = 1337 },
            cancellationSource.Token
        );

        ObjectResult result = Assert.IsType<ObjectResult>(action.Result);
        Assert.Equal(499, result.StatusCode);
        Assert.Equal("request cancelled", result.Value);
        repository.VerifyAll();
    }

    /// <summary>
    /// Test case: Get Multiple instances without specifying instance owner partyId.
    /// Expected: Returns status bad request.
    /// </summary>
    [Fact]
    public async Task GetMany_UserRequestsInstancesNoPartyIdDefined_ReturnsBadRequest()
    {
        // Arrange
        string requestUri = $"{BasePath}";

        HttpClient client = GetTestClient();
        string token = PrincipalUtil.GetToken(3, 1337);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        string expected =
            "Either InstanceOwnerPartyId or InstanceOwnerIdentifier need to be defined.";

        // Act
        HttpResponseMessage response = await client.GetAsync(requestUri);
        ProblemDetails problem = await response.Content.ReadFromJsonAsync<ProblemDetails>();

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(expected, problem.Detail);
    }

    /// <summary>
    /// Test case: Get Multiple instances without specifying instance owner partyId.
    /// Expected: Returns status bad request.
    /// </summary>
    [Fact]
    public async Task GetMany_UserRequestsInstancesNoPartyIdButWithWrongInstanceOwnerIdDefined_ReturnsBadRequest()
    {
        // Arrange
        string requestUri = $"{BasePath}";

        HttpClient client = GetTestClient();
        string token = PrincipalUtil.GetToken(3, 1337);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        client.DefaultRequestHeaders.Add("X-Ai-InstanceOwnerIdentifier", "something:3312321321");
        string expected = "Invalid InstanceOwnerIdentifier.";

        // Act
        HttpResponseMessage response = await client.GetAsync(requestUri);
        ProblemDetails problem = await response.Content.ReadFromJsonAsync<ProblemDetails>();

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(expected, problem.Detail);
    }

    /// <summary>
    /// Test case: Get Multiple instances with person number and without specifying instance owner partyId.
    /// Expected: Returns internal server error.
    /// </summary>
    [Fact]
    public async Task GetMany_UserRequestsInstancesNoPartyIdDefinedAndWithPerson_ReturnsOK()
    {
        // Arrange
        string requestUri = $"{BasePath}";
        int partyId = 1337;

        Mock<IRegisterService> registerService = new Mock<IRegisterService>();
        registerService
            .Setup(x =>
                x.PartyLookup(It.Is<string>(p => p == "33312321321"), It.Is<string>(o => o == null))
            )
            .ReturnsAsync(partyId);

        HttpClient client = GetTestClient(null, registerService);
        string token = PrincipalUtil.GetToken(3, partyId);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        client.DefaultRequestHeaders.Add("X-Ai-InstanceOwnerIdentifier", "Person:33312321321");

        // Act
        HttpResponseMessage response = await client.GetAsync(requestUri);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        registerService.VerifyAll();
    }

    /// <summary>
    /// Test case: Get Multiple instances with person number and instance owner partyId.
    /// Expected: Returns status bad request.
    /// </summary>
    [Fact]
    public async Task GetMany_UserRequestsInstancesWithPartyIdDefinedAndWithPerson_ReturnsBadRequest()
    {
        // Arrange
        string requestUri = $"{BasePath}?instanceOwner.partyId=1600";
        int partyId = 1337;
        string expected =
            "Both InstanceOwner.PartyId and InstanceOwnerIdentifier cannot be present at the same time.";

        HttpClient client = GetTestClient();
        string token = PrincipalUtil.GetToken(3, partyId);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        client.DefaultRequestHeaders.Add("X-Ai-InstanceOwnerIdentifier", "Person:33312321321");

        // Act
        HttpResponseMessage response = await client.GetAsync(requestUri);
        ProblemDetails problem = await response.Content.ReadFromJsonAsync<ProblemDetails>();

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(expected, problem.Detail);
    }

    /// <summary>
    /// Test case: Get Multiple instances with organisation number and without specifying instance owner partyId.
    /// Expected: Returns internal server error.
    /// </summary>
    [Fact]
    public async Task GetMany_UserRequestsInstancesNoPartyIdDefinedAndWithOrganisation_ReturnsOK()
    {
        // Arrange
        string requestUri = $"{BasePath}";
        int partyId = 1337;

        Mock<IRegisterService> registerService = new Mock<IRegisterService>();
        registerService
            .Setup(x =>
                x.PartyLookup(It.Is<string>(p => p == null), It.Is<string>(o => o == "333123213"))
            )
            .ReturnsAsync(partyId);

        HttpClient client = GetTestClient(null, registerService);
        string token = PrincipalUtil.GetToken(3, partyId);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        client.DefaultRequestHeaders.Add("X-Ai-InstanceOwnerIdentifier", "Organisation:333123213");

        // Act
        HttpResponseMessage response = await client.GetAsync(requestUri);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        registerService.VerifyAll();
    }

    /// <summary>
    /// Test case: Get empty list of instances with wrong organisation number and without specifying instance owner partyId.
    /// Expected: Returns empty list of instances with HTTP status OK.
    /// </summary>
    [Fact]
    public async Task GetEmptyListOfInstances_UserRequestsInstancesNoPartyIdDefinedAndWithOrganisation_ReturnsOK()
    {
        // Arrange
        string requestUri = $"{BasePath}";
        int partyId = -1;

        Mock<IRegisterService> registerService = new Mock<IRegisterService>();
        registerService
            .Setup(x =>
                x.PartyLookup(It.Is<string>(p => p == null), It.Is<string>(o => o == "333123213"))
            )
            .ReturnsAsync(partyId);

        HttpClient client = GetTestClient(null, registerService);
        string token = PrincipalUtil.GetToken(3, partyId);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        client.DefaultRequestHeaders.Add("X-Ai-InstanceOwnerIdentifier", "Organisation:333123213");

        // Act
        HttpResponseMessage response = await client.GetAsync(requestUri);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        registerService.VerifyAll();
    }

    /// <summary>
    /// Test case: Get Multiple instances with an identifier that passes the format check but is rejected by Register.
    /// Expected: Controller returns 400 bad request.
    /// </summary>
    [Theory]
    [InlineData("Organisation:333123213", null, "333123213", "Organization number is not valid.")]
    [InlineData("Person:33312321321", "33312321321", null, "Person number is not valid.")]
    public async Task GetMany_UserRequestsInstancesWithIdentifierRejectedByRegister_ReturnsBadRequest(
        string identifier,
        string expectedPerson,
        string expectedOrgNo,
        string expectedResponseMessage
    )
    {
        // Arrange
        string requestUri = $"{BasePath}";
        int partyId = 1337;

        Mock<IRegisterService> registerService = new Mock<IRegisterService>();
        registerService
            .Setup(x => x.PartyLookup(expectedPerson, expectedOrgNo))
            .ThrowsAsync(
                new PlatformHttpException(
                    new HttpResponseMessage(HttpStatusCode.BadRequest),
                    "400 - Bad Request"
                )
            );

        HttpClient client = GetTestClient(null, registerService);
        string token = PrincipalUtil.GetToken(3, partyId);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        client.DefaultRequestHeaders.Add("X-Ai-InstanceOwnerIdentifier", identifier);

        // Act
        HttpResponseMessage response = await client.GetAsync(requestUri);
        ProblemDetails problem = await response.Content.ReadFromJsonAsync<ProblemDetails>();

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(expectedResponseMessage, problem.Detail);
        registerService.VerifyAll();
    }

    /// <summary>
    /// Test case: Get Multiple instances with a party type that is neither person nor organisation.
    /// Expected: Controller returns 400 bad request without calling Register.
    /// </summary>
    [Theory]
    [InlineData("SubUnit:123456789")]
    [InlineData("2:123456789")]
    [InlineData("7:123456789")]
    [InlineData("-1:123456789")]
    public async Task GetMany_UserRequestsInstancesWithUnsupportedPartyType_ReturnsBadRequest(
        string identifier
    )
    {
        // Arrange
        string requestUri = $"{BasePath}";
        int partyId = 1337;
        string expectedResponseMessage = "Invalid InstanceOwnerIdentifier.";

        Mock<IRegisterService> registerService = new Mock<IRegisterService>();

        HttpClient client = GetTestClient(null, registerService);
        string token = PrincipalUtil.GetToken(3, partyId);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        client.DefaultRequestHeaders.Add("X-Ai-InstanceOwnerIdentifier", identifier);

        // Act
        HttpResponseMessage response = await client.GetAsync(requestUri);
        ProblemDetails problem = await response.Content.ReadFromJsonAsync<ProblemDetails>();

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(expectedResponseMessage, problem.Detail);
        registerService.Verify(
            x => x.PartyLookup(It.IsAny<string>(), It.IsAny<string>()),
            Times.Never
        );
    }

    /// <summary>
    /// Test case: Get Multiple instances when Register fails with a server error during party lookup.
    /// Expected: Returns internal server error.
    /// </summary>
    [Fact]
    public async Task GetMany_UserRequestsInstancesAndRegisterLookupFails_ReturnsInternalServerError()
    {
        // Arrange
        string requestUri = $"{BasePath}";
        int partyId = 1337;

        Mock<IRegisterService> registerService = new Mock<IRegisterService>();
        registerService
            .Setup(x => x.PartyLookup(null, "333123213"))
            .ThrowsAsync(
                new PlatformHttpException(
                    new HttpResponseMessage(HttpStatusCode.InternalServerError),
                    "500 - Internal Server Error"
                )
            );

        HttpClient client = GetTestClient(null, registerService);
        string token = PrincipalUtil.GetToken(3, partyId);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        client.DefaultRequestHeaders.Add("X-Ai-InstanceOwnerIdentifier", "Organisation:333123213");

        // Act
        HttpResponseMessage response = await client.GetAsync(requestUri);

        // Assert
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        registerService.VerifyAll();
    }

    /// <summary>
    /// Test case: Get Multiple instances with invalid organisation number and without specifying instance owner partyId.
    /// Expected: Controller returns 400 bad request.
    /// </summary>
    [Fact]
    public async Task GetMany_UserRequestsInstancesNoPartyIdDefinedAndWithInvalidOrganisation_ReturnsBadRequest()
    {
        // Arrange
        string requestUri = $"{BasePath}";
        int partyId = 1337;
        string expectedResponseMessage = "Organization number needs to be exactly 9 digits.";

        HttpClient client = GetTestClient(null, null);
        string token = PrincipalUtil.GetToken(3, partyId);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        client.DefaultRequestHeaders.Add("X-Ai-InstanceOwnerIdentifier", "Organisation:33312");

        // Act
        HttpResponseMessage response = await client.GetAsync(requestUri);
        ProblemDetails problem = await response.Content.ReadFromJsonAsync<ProblemDetails>();

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(expectedResponseMessage, problem.Detail);
    }

    /// <summary>
    /// Test case: Get Multiple instances with invalid organisation number and without specifying instance owner partyId.
    /// Expected: Controller returns 400 bad request.
    /// </summary>
    [Fact]
    public async Task GetMany_UserRequestsInstancesNoPartyIdDefinedAndWithInvalidPerson_ReturnsBadRequest()
    {
        // Arrange
        string requestUri = $"{BasePath}";
        int partyId = 1337;
        string expectedResponseMessage = "Person number needs to be exactly 11 digits.";

        HttpClient client = GetTestClient(null, null);
        string token = PrincipalUtil.GetToken(3, partyId);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        client.DefaultRequestHeaders.Add("X-Ai-InstanceOwnerIdentifier", "Person:33312");

        // Act
        HttpResponseMessage response = await client.GetAsync(requestUri);
        ProblemDetails problem = await response.Content.ReadFromJsonAsync<ProblemDetails>();

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(expectedResponseMessage, problem.Detail);
    }

    /// <summary>
    /// Test case: Get Multiple instances and specifying status.isHardDeleted=true.
    /// Expected: No instances included in response.
    /// </summary>
    [Fact]
    public async Task GetMany_UserRequestsHardDeletedInstances_EmptyListReturned()
    {
        // Arrange
        string requestUri = $"{BasePath}?instanceOwner.partyId=1337&status.IsHardDeleted=true";

        HttpClient client = GetTestClient();
        string token = PrincipalUtil.GetToken(3, 1337);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        // Act
        HttpResponseMessage response = await client.GetAsync(requestUri);
        string responseMessage = await response.Content.ReadAsStringAsync();
        QueryResponse<Instance> queryResponse = JsonConvert.DeserializeObject<
            QueryResponse<Instance>
        >(responseMessage);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(0, queryResponse.Count);
    }

    /// <summary>
    /// Test case: Get Multiple instances for a partyId.
    /// Expected: status.isHardDeleted=false is included in query parameters sent to repository.
    /// </summary>
    [Fact]
    public async Task GetMany_UserRequestsInstances_HardDeletedFalseQueryParamIncluded()
    {
        // Arrange
        Mock<IInstanceRepository> irm = new();
        irm.Setup(irm =>
                irm.GetInstancesFromQuery(
                    It.Is<InstanceQueryParameters>(e => e.IsHardDeleted == false),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(new InstanceQueryResult { Instances = [] });

        string requestUri = $"{BasePath}?instanceOwner.partyId=1337";

        HttpClient client = GetTestClient(irm);
        string token = PrincipalUtil.GetToken(3, 1337);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        // Act
        HttpResponseMessage response = await client.GetAsync(requestUri);
        string responseMessage = await response.Content.ReadAsStringAsync();
        JsonConvert.DeserializeObject<QueryResponse<Instance>>(responseMessage);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        irm.VerifyAll();
    }

    /// <summary>
    /// Test case: Get instances filtering on the A2 archive reference data value.
    /// Expected: dataValues.A2ArchRef is forwarded and the query targets altinn main version 2.
    /// </summary>
    [Fact]
    public async Task GetMany_A2ArchRefProvided_TargetsMainVersion2()
    {
        // Arrange
        Mock<IInstanceRepository> irm = new();
        irm.Setup(irm =>
                irm.GetInstancesFromQuery(
                    It.Is<InstanceQueryParameters>(e =>
                        e.DataValuesA2ArchRef == "123456" && e.MainVersionInclude == 2
                    ),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(new InstanceQueryResult { Instances = [] });

        string requestUri = $"{BasePath}?instanceOwner.partyId=1337&dataValues.A2ArchRef=123456";

        HttpClient client = GetTestClient(irm);
        string token = PrincipalUtil.GetToken(3, 1337);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        // Act
        HttpResponseMessage response = await client.GetAsync(requestUri);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        irm.VerifyAll();
    }

    /// <summary>
    /// Test case: Get instances filtering on the A3 reference.
    /// Expected: A3Ref is forwarded and the query targets altinn main version 3.
    /// </summary>
    [Fact]
    public async Task GetMany_A3RefProvided_TargetsMainVersion3()
    {
        // Arrange
        Mock<IInstanceRepository> irm = new();
        irm.Setup(irm =>
                irm.GetInstancesFromQuery(
                    It.Is<InstanceQueryParameters>(e =>
                        e.A3Ref == "b7fe18ccff30" && e.MainVersionInclude == 3
                    ),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(new InstanceQueryResult { Instances = [] });

        string requestUri = $"{BasePath}?instanceOwner.partyId=1337&A3Ref=b7fe18ccff30";

        HttpClient client = GetTestClient(irm);
        string token = PrincipalUtil.GetToken(3, 1337);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        // Act
        HttpResponseMessage response = await client.GetAsync(requestUri);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        irm.VerifyAll();
    }

    /// <summary>
    /// Test case: Get instances filtering on an A3 reference of the wrong length.
    /// Expected: A 400 Bad Request is returned and the repository is never queried.
    /// </summary>
    [Theory]
    [InlineData("b7fe18cc")]
    [InlineData("b7fe18ccff3012")]
    public async Task GetMany_A3RefInvalidLength_ReturnsBadRequest(string a3Ref)
    {
        // Arrange
        Mock<IInstanceRepository> irm = new();

        string requestUri = $"{BasePath}?instanceOwner.partyId=1337&A3Ref={a3Ref}";

        HttpClient client = GetTestClient(irm);
        string token = PrincipalUtil.GetToken(3, 1337);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        // Act
        HttpResponseMessage response = await client.GetAsync(requestUri);
        ProblemDetails problem = await response.Content.ReadFromJsonAsync<ProblemDetails>();

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("The A3 reference needs to be exactly 12 characters long.", problem.Detail);
        irm.Verify(
            r =>
                r.GetInstancesFromQuery(
                    It.IsAny<InstanceQueryParameters>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Never
        );
    }

    [Fact]
    public async Task GetMany_ContainsContinuationToken_CorrectContTokenInSelfLink()
    {
        // Arrange
        Mock<IInstanceRepository> irm = new();
        irm.Setup(irm =>
                irm.GetInstancesFromQuery(
                    It.Is<InstanceQueryParameters>(e => e.IsHardDeleted == false),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(new InstanceQueryResult { Instances = [] });

        string requestUri =
            $"{BasePath}?instanceOwner.partyId=1337&continuationToken=thisIsTheFirstToken";

        HttpClient client = GetTestClient(irm);
        string token = PrincipalUtil.GetToken(3, 1337);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        // Act
        HttpResponseMessage response = await client.GetAsync(requestUri);
        string responseMessage = await response.Content.ReadAsStringAsync();
        QueryResponse<Instance> queryResponse = JsonConvert.DeserializeObject<
            QueryResponse<Instance>
        >(responseMessage);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("continuationToken=thisIsTheFirstToken", queryResponse.Self);
    }

    /// <summary>
    /// Test case: Get Multiple instances without specifying org.
    /// Expected: Returns status bad request.
    /// </summary>
    [Fact]
    public async Task GetMany_OrgRequestsInstancesNoOrgDefined_ReturnsBadRequest()
    {
        // Arrange
        string requestUri = $"{BasePath}";

        HttpClient client = GetTestClient();
        string token = PrincipalUtil.GetOrgToken(
            "testOrg",
            scope: "altinn:serviceowner/instances.read"
        );
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        string expected = "Org or AppId must be defined.";

        // Act
        HttpResponseMessage response = await client.GetAsync(requestUri);
        ProblemDetails problem = await response.Content.ReadFromJsonAsync<ProblemDetails>();

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(expected, problem.Detail);
    }

    /// <summary>
    /// Test case: Get Multiple instances using client with incorrect scope.
    /// Expected: Returns status forbidden.
    /// </summary>
    [Fact]
    public async Task GetMany_IncorrectScope_ReturnsForbidden()
    {
        // Arrange
        string requestUri = $"{BasePath}?org=testOrg";

        HttpClient client = GetTestClient();
        string token = PrincipalUtil.GetOrgToken(
            "testOrg",
            scope: "altinn:serviceowner/instances.write"
        );
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        // Act
        HttpResponseMessage response = await client.GetAsync(requestUri);

        // Assert
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    /// <summary>
    /// Test case: Get Multiple instances using client with sync adapter scope should work.
    /// Expected: Returns status forbidden.
    /// </summary>
    [Fact]
    public async Task GetMany_SyncAdapterScope_OK()
    {
        // Arrange
        string requestUri = $"{BasePath}?org=ttd";

        var expectedNoInstances = 14;

        HttpClient client = GetTestClient();
        string token = PrincipalUtil.GetOrgToken(
            "testOrg",
            scope: "altinn:storage/instances.syncadapter"
        );
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        // Act
        HttpResponseMessage response = await client.GetAsync(requestUri);
        string json = await response.Content.ReadAsStringAsync();
        QueryResponse<Instance> queryResponse = JsonConvert.DeserializeObject<
            QueryResponse<Instance>
        >(json);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(expectedNoInstances, queryResponse.Count);
    }

    /// <summary>
    /// Scenario:
    ///   The sync adapter calls the API via apps-endpoints authenticated digdir, which is not the app's service owner.
    ///   This should be allowed regardless of policy.
    /// Result:
    ///   Returns status is OK.
    /// </summary>
    [Fact]
    public async Task GetMany_QueryingDifferentOrgThanInClaims_ReturnsOKIfSyncAdapter()
    {
        // Arrange
        string requestUri =
            $"{BasePath}?instanceOwner.PartyId=1337&appId=sfvt/test-read-app-no-permission";

        HttpClient client = GetTestClient();
        string token = PrincipalUtil.GetOrgToken(
            "digdir",
            scope: "altinn:storage/instances.syncadapter"
        );
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        // Act
        HttpResponseMessage response = await client.GetAsync(requestUri);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    /// <summary>
    /// Scenario:
    ///   An app owner calls the API via apps-endpoints with a token that specifies a different
    ///   organization than the service owner. As long as the policy file does not explicitly
    ///   allow the different organization to access instances, the request should be denied.
    /// Result:
    ///   Returns status is Forbidden.
    /// </summary>
    [Fact]
    public async Task GetMany_QueryingDifferentOrgThanInClaims_ReturnsForbiddenIfDifferentOrgIsNotAuthenticatedWithPolicyFile()
    {
        // Arrange
        string requestUri =
            $"{BasePath}?instanceOwner.PartyId=1337&appId=sfvt/test-read-app-no-permission";

        HttpClient client = GetTestClient();
        string token = PrincipalUtil.GetOrgToken(
            "digdir",
            scope: "altinn:serviceowner/instances.read"
        );
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        // Act
        HttpResponseMessage response = await client.GetAsync(requestUri);

        // Assert
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    /// <summary>
    /// Scenario:
    ///   An app owner calls the API via apps-endpoints with a token that specifies the same organization
    ///   as the service owner. The policy file does not explicitly allow the different organization to access
    ///   instances, the request should still be allowed.
    /// Result:
    ///   Returns status is OK.
    /// </summary>
    [Fact]
    public async Task GetMany_QueryingSameOrgAsInClaims_ReturnsOk()
    {
        // Arrange
        string requestUri = $"{BasePath}?instanceOwner.PartyId=1337&appId=sfvt/app-without-policy";

        HttpClient client = GetTestClient();
        string token = PrincipalUtil.GetOrgToken(
            "sfvt",
            scope: "altinn:serviceowner/instances.read"
        );
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        // Act
        HttpResponseMessage response = await client.GetAsync(requestUri);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    /// <summary>
    /// Scenario:
    ///   An app owner calls the API via apps-endpoints with a token that specifies a different
    ///   organization than the service owner. As long as the policy file specifies that the different
    ///   organization should be allowed to access instances, the request should be allowed.
    /// Result:
    ///   Returns status OK.
    /// </summary>
    [Fact]
    public async Task GetMany_QueryingDifferentOrgThanInClaims_ReturnsOkIfDifferentOrgIsAuthenticatedWithPolicyFile()
    {
        // Arrange
        string requestUri = $"{BasePath}?instanceOwner.PartyId=1337&appId=sfvt/test-read-app";

        HttpClient client = GetTestClient();
        string token = PrincipalUtil.GetOrgToken(
            "digdir",
            scope: "altinn:serviceowner/instances.read"
        );
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        // Act
        HttpResponseMessage response = await client.GetAsync(requestUri);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    /// <summary>
    /// Scenario:
    ///   A stakeholder calls the complete operation to indicate that they consider the instance as completed.
    ///   The stakeholder is authorized and it is the first times they make this call.
    /// Result:
    ///   The given instance is updated with a new entry in CompleteConfirmations.
    /// </summary>
    [Fact]
    public async Task AddCompleteConfirmation_PostAsValidAppOwner_RespondsWithUpdatedInstance()
    {
        // Arrange
        string org = "tdd";
        int instanceOwnerPartyId = 1337;
        string instanceGuid = "2f7fa5ce-e878-4e1f-a241-8c0eb1a83eab";
        string instanceId = $"{instanceOwnerPartyId}/{instanceGuid}";
        string requestUri = $"{BasePath}/{instanceOwnerPartyId}/{instanceGuid}/complete";

        HttpClient client = GetTestClient();

        string token = PrincipalUtil.GetOrgToken(org);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        // Act
        HttpResponseMessage response = await client.PostAsync(
            requestUri,
            new StringContent(string.Empty)
        );

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        string json = await response.Content.ReadAsStringAsync();
        Instance updatedInstance = JsonConvert.DeserializeObject<Instance>(json);

        // Don't compare original and updated instance in asserts. The two instances are identical.
        Assert.NotNull(updatedInstance);
        Assert.Equal(org, updatedInstance.CompleteConfirmations[0].StakeholderId);
        Assert.Equal("111111111", updatedInstance.LastChangedBy);
        Assert.Equal(instanceId, updatedInstance.Id);
    }

    /// <summary>
    /// Scenario:
    ///   A stakeholder calls the complete operation to indicate that they consider the instance as completed.
    ///   Something goes wrong when trying to save the updated instancee.
    /// Result:
    ///   The operation returns status InternalServerError
    /// </summary>
    [Fact]
    public async Task AddCompleteConfirmation_ExceptionDuringInstanceUpdate_ReturnsInternalServerError()
    {
        // Arrange
        string org = "tdd";
        int instanceOwnerPartyId = 1337;
        string instanceGuid = "d3b326de-2dd8-49a1-834a-b1d23b11e540";
        string requestUri = $"{BasePath}/{instanceOwnerPartyId}/{instanceGuid}/complete";

        HttpClient client = GetTestClient();

        string token = PrincipalUtil.GetOrgToken(org);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        // Act
        HttpResponseMessage response = await client.PostAsync(
            requestUri,
            new StringContent(string.Empty)
        );

        // Assert
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
    }

    /// <summary>
    /// Scenario:
    ///   A user without the required role calls the complete operation.
    /// Result:
    ///   The inline authorization denies the request and returns status Forbidden.
    /// </summary>
    [Fact]
    public async Task AddCompleteConfirmation_UserNotAuthorized_ReturnsForbidden()
    {
        // Arrange
        int instanceOwnerPartyId = 1337;
        string instanceGuid = "2f7fa5ce-e878-4e1f-a241-8c0eb1a83eab";
        string requestUri = $"{BasePath}/{instanceOwnerPartyId}/{instanceGuid}/complete";

        HttpClient client = GetTestClient();

        string token = PrincipalUtil.GetToken(3, 1337, 3);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        // Act
        HttpResponseMessage response = await client.PostAsync(
            requestUri,
            new StringContent(string.Empty)
        );

        // Assert
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    /// <summary>
    /// Scenario:
    ///   A stakeholder calls the complete operation to indicate that they consider the instance as completed, but
    ///   they have already done so from before. The API makes no changes and return the original instancee.
    /// Result:
    ///   The given instance keeps the existing complete confirmation.
    /// </summary>
    [Fact]
    public async Task AddCompleteConfirmation_PostAsValidAppOwnerTwice_RespondsWithSameInstance()
    {
        // Arrange
        string org = "tdd";
        int instanceOwnerPartyId = 1337;
        string instanceGuid = "ef1b16fc-4566-4577-b2d8-db74fbee4f7c";
        string requestUri = $"{BasePath}/{instanceOwnerPartyId}/{instanceGuid}/complete";

        HttpClient client = GetTestClient();

        string token = PrincipalUtil.GetOrgToken(org);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        // Act
        HttpResponseMessage response = await client.PostAsync(
            requestUri,
            new StringContent(string.Empty)
        );

        if (response.StatusCode.Equals(HttpStatusCode.InternalServerError))
        {
            string serverContent = await response.Content.ReadAsStringAsync();
            throw new Exception(serverContent);
        }

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        string json = await response.Content.ReadAsStringAsync();
        Instance updatedInstance = JsonConvert.DeserializeObject<Instance>(json);

        // Don't compare original and updated instance. The two variables point to the same instance.
        Assert.NotNull(updatedInstance);
        Assert.Equal(org, updatedInstance.CompleteConfirmations[0].StakeholderId);
        Assert.Equal("1337", updatedInstance.LastChangedBy);

        // Verify it is the stored instance that is returned
        Assert.Equal(6, updatedInstance.CompleteConfirmations[0].ConfirmedOn.Minute);
    }

    /// <summary>
    /// Scenario:
    ///   A stakeholder calls the complete operation on an instance that does not exist.
    /// Result:
    ///   The response has status code 404.
    /// </summary>
    [Fact]
    public async Task AddCompleteConfirmation_CompleteNonExistentInstance_RespondsWithNotFound()
    {
        // Arrange
        string org = "tdd";
        int instanceOwnerPartyId = 1337;
        string instanceGuid = "406d1e74-e4f5-4df1-833f-06ef16246a6f";
        string requestUri = $"{BasePath}/{instanceOwnerPartyId}/{instanceGuid}/complete";

        HttpClient client = GetTestClient();

        string token = PrincipalUtil.GetOrgToken(org);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        // Act
        HttpResponseMessage response = await client.PostAsync(
            requestUri,
            new StringContent(string.Empty)
        );

        // Assert
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    /// <summary>
    /// Scenario:
    ///   An org that does not own the app calls the complete operation.
    /// Result:
    ///   The response has status code 403.
    /// </summary>
    [Fact]
    public async Task AddCompleteConfirmation_OrgNotOwningApp_ReturnsForbidden()
    {
        // Arrange
        string org = "brg";
        int instanceOwnerPartyId = 1337;
        string instanceGuid = "8727385b-e7cb-4bf2-b042-89558c612826";
        string requestUri = $"{BasePath}/{instanceOwnerPartyId}/{instanceGuid}/complete";

        HttpClient client = GetTestClient();

        string token = PrincipalUtil.GetOrgToken(org);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        // Act
        HttpResponseMessage response = await client.PostAsync(
            requestUri,
            new StringContent(string.Empty)
        );

        // Assert
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    /// <summary>
    /// Scenario:
    /// Update read status for an instance where the status has not been initialized yet.
    /// Result:
    /// Read status is successfuly updated and the updated instance returned.
    /// </summary>
    [Fact]
    public async Task UpdateReadStatus_SetInitialReadStatus_ReturnsUpdatedInstance()
    {
        // Arrange
        int instanceOwnerPartyId = 1337;
        string instanceGuid = "824e8304-ad9e-4d79-ac75-bcfa7213223b";

        ReadStatus expectedReadStus = ReadStatus.Read;

        string requestUri =
            $"{BasePath}/{instanceOwnerPartyId}/{instanceGuid}/readstatus?status=read";

        HttpClient client = GetTestClient();

        string token = PrincipalUtil.GetToken(3, 1337, 2);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        HttpRequestMessage httpRequestMessage = new HttpRequestMessage(HttpMethod.Put, requestUri);

        // Act
        HttpResponseMessage response = await client.SendAsync(httpRequestMessage);

        string json = await response.Content.ReadAsStringAsync();
        Instance updatedInstance = JsonConvert.DeserializeObject<Instance>(json);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(expectedReadStus, updatedInstance.Status.ReadStatus);
    }

    /// <summary>
    /// Scenario:
    /// Update read status for an instance with current status 'read'.
    /// Result:
    /// Read status is successfuly updated and the updated instance returned.
    /// </summary>
    [Fact]
    public async Task UpdateReadStatus_FromReadToUnread_ReturnsUpdatedInstance()
    {
        // Arrange
        int instanceOwnerPartyId = 1337;
        string instanceGuid = "d9a586ca-17ab-453d-9fc5-35eaadb3369b";
        ReadStatus expectedReadStus = ReadStatus.Unread;

        string requestUri =
            $"{BasePath}/{instanceOwnerPartyId}/{instanceGuid}/readstatus?status=unread";
        HttpClient client = GetTestClient();

        string token = PrincipalUtil.GetToken(3, 1337, 2);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        HttpRequestMessage httpRequestMessage = new HttpRequestMessage(HttpMethod.Put, requestUri);

        // Act
        HttpResponseMessage response = await client.SendAsync(httpRequestMessage);

        string json = await response.Content.ReadAsStringAsync();
        Instance updatedInstance = JsonConvert.DeserializeObject<Instance>(json);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(expectedReadStus, updatedInstance.Status.ReadStatus);
    }

    /// <summary>
    /// Scenario:
    /// Trying to update an instance with an invalid read status.
    /// Result:
    /// Response code is bad request.
    /// </summary>
    [Fact]
    public async Task UpdateReadStatus_InvalidStatus_ReturnsBadRequest()
    {
        // Arrange
        int instanceOwnerPartyId = 1337;
        string instanceGuid = "d9a586ca-17ab-453d-9fc5-35eaadb3369b";
        string expectedMessage =
            $"Invalid read status: invalid. Accepted types include: {string.Join(", ", Enum.GetNames<ReadStatus>())}";

        string requestUri =
            $"{BasePath}/{instanceOwnerPartyId}/{instanceGuid}/readstatus?status=invalid";
        HttpClient client = GetTestClient();

        string token = PrincipalUtil.GetToken(3, 1337, 2);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        HttpRequestMessage httpRequestMessage = new HttpRequestMessage(HttpMethod.Put, requestUri);

        // Act
        HttpResponseMessage response = await client.SendAsync(httpRequestMessage);
        ProblemDetails problem = await response.Content.ReadFromJsonAsync<ProblemDetails>();

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(expectedMessage, problem?.Detail);
    }

    /// <summary>
    /// Scenario:
    /// Update substatus for an instance where the substatus has not been initialized yet.
    /// Result:
    /// substatus is successfuly updated and the updated instance returned.
    /// </summary>
    [Fact]
    public async Task UpdateSubstatus_SetInitialSubstatus_ReturnsUpdatedInstance()
    {
        // Arrange
        int instanceOwnerPartyId = 1337;
        string instanceGuid = "20475edd-dc38-4ae0-bd64-1b20643f506c";

        Substatus expectedSubstatus = new Substatus
        {
            Label = "Substatus.Approved.Label",
            Description = "Substatus.Approved.Description",
        };

        string requestUri = $"{BasePath}/{instanceOwnerPartyId}/{instanceGuid}/substatus";

        HttpClient client = GetTestClient();

        string token = PrincipalUtil.GetOrgToken("tdd");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        HttpRequestMessage httpRequestMessage = new HttpRequestMessage(HttpMethod.Put, requestUri)
        {
            Content = JsonContent.Create(
                expectedSubstatus,
                new MediaTypeHeaderValue("application/json")
            ),
        };

        // Act
        HttpResponseMessage response = await client.SendAsync(httpRequestMessage);

        string json = await response.Content.ReadAsStringAsync();
        Instance updatedInstance = JsonConvert.DeserializeObject<Instance>(json);

        // Assert
        Assert.NotNull(updatedInstance);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(expectedSubstatus.Label, updatedInstance.Status.Substatus.Label);
        Assert.Equal(expectedSubstatus.Description, updatedInstance.Status.Substatus.Description);
        Assert.Equal("111111111", updatedInstance.LastChangedBy);
        Assert.True(updatedInstance.LastChanged > DateTime.UtcNow.AddMinutes(-5));
    }

    /// <summary>
    /// Scenario:
    /// Update substatus for an instance where there is a pre-existing substatus.
    /// Result:
    /// substatus is completely overwritten by the new substatus.
    /// </summary>
    [Fact]
    public async Task UpdateSubstatus_OverwriteSubstatus_DescriptionIsEmpty()
    {
        // Arrange
        int instanceOwnerPartyId = 1337;
        string instanceGuid = "67f568ce-f114-48e7-ba12-dd422f73667a";

        Substatus expectedSubstatus = new Substatus { Label = "Substatus.Approved.Label" };

        string requestUri = $"{BasePath}/{instanceOwnerPartyId}/{instanceGuid}/substatus";

        HttpClient client = GetTestClient();

        string token = PrincipalUtil.GetOrgToken("tdd");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        HttpRequestMessage httpRequestMessage = new HttpRequestMessage(HttpMethod.Put, requestUri)
        {
            Content = JsonContent.Create(
                expectedSubstatus,
                new MediaTypeHeaderValue("application/json")
            ),
        };

        // Act
        HttpResponseMessage response = await client.SendAsync(httpRequestMessage);

        string json = await response.Content.ReadAsStringAsync();
        Instance updatedInstance = JsonConvert.DeserializeObject<Instance>(json);

        // Assert
        Assert.NotNull(updatedInstance);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(expectedSubstatus.Label, updatedInstance.Status.Substatus.Label);
        Assert.Equal(expectedSubstatus.Description, updatedInstance.Status.Substatus.Description);
        Assert.Equal("111111111", updatedInstance.LastChangedBy);
        Assert.True(updatedInstance.LastChanged > DateTime.UtcNow.AddMinutes(-5));
    }

    /// <summary>
    /// Scenario:
    /// Actor with user claims attemts to update substatus for an instance.
    /// Result:
    /// Response is 403 forbidden.
    /// </summary>
    [Fact]
    public async Task UpdateSubstatus_EndUserTriestoSetSubstatus_ReturnsForbidden()
    {
        // Arrange
        int instanceOwnerPartyId = 1337;
        string instanceGuid = "824e8304-ad9e-4d79-ac75-bcfa7213223b";

        Substatus substatus = new Substatus
        {
            Label = "Substatus.Approved.Label",
            Description = "Substatus.Approved.Description",
        };

        string requestUri = $"{BasePath}/{instanceOwnerPartyId}/{instanceGuid}/substatus";

        HttpClient client = GetTestClient();

        string token = PrincipalUtil.GetToken(3, 1337);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        HttpRequestMessage httpRequestMessage = new HttpRequestMessage(HttpMethod.Put, requestUri)
        {
            Content = JsonContent.Create(substatus, new MediaTypeHeaderValue("application/json")),
        };

        // Act
        HttpResponseMessage response = await client.SendAsync(httpRequestMessage);

        // Assert
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    /// <summary>
    /// Scenario:
    /// Org tries to update substatus without setting label.
    /// Result:
    /// Response is 400 bas request.
    /// </summary>
    [Fact]
    public async Task UpdateSubstatus_MissingLabel_ReturnsBadRequest()
    {
        // Arrange
        int instanceOwnerPartyId = 1337;
        string instanceGuid = "824e8304-ad9e-4d79-ac75-bcfa7213223b";

        Substatus substatus = new Substatus { Description = "Substatus.Approved.Description" };

        string requestUri = $"{BasePath}/{instanceOwnerPartyId}/{instanceGuid}/substatus";

        HttpClient client = GetTestClient();

        string token = PrincipalUtil.GetOrgToken("tdd");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        HttpRequestMessage httpRequestMessage = new HttpRequestMessage(HttpMethod.Put, requestUri)
        {
            Content = JsonContent.Create(substatus, new MediaTypeHeaderValue("application/json")),
        };

        // Act
        HttpResponseMessage response = await client.SendAsync(httpRequestMessage);

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    /// <summary>
    /// Scenario:
    /// Add presentation fields to an instance that doesn't have any existing presentation fields
    /// Result:
    /// Presentation fields are successfully added and the updated instance returned.
    /// </summary>
    [Fact]
    public async Task UpdatePresentationFields_NoPreviousFieldsSet_ReturnsUpdatedInstance()
    {
        // Arrange
        int instanceOwnerPartyId = 1337;
        string instanceGuid = "20a1353e-91cf-44d6-8ff7-f68993638ffe";

        PresentationTexts presentationTexts = new PresentationTexts
        {
            Texts = new Dictionary<string, string> { { "key1", "value1" }, { "key2", "value2" } },
        };

        string requestUri = $"{BasePath}/{instanceOwnerPartyId}/{instanceGuid}/presentationtexts";

        HttpClient client = GetTestClient();

        string token = PrincipalUtil.GetToken(3, 1337);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        HttpRequestMessage httpRequestMessage = new HttpRequestMessage(HttpMethod.Put, requestUri)
        {
            Content = JsonContent.Create(
                presentationTexts,
                new MediaTypeHeaderValue("application/json")
            ),
        };

        // Act
        HttpResponseMessage response = await client.SendAsync(httpRequestMessage);

        string json = await response.Content.ReadAsStringAsync();
        Instance updatedInstance = JsonConvert.DeserializeObject<Instance>(json);
        Dictionary<string, string> actual = updatedInstance.PresentationTexts;

        // Assert
        Assert.NotNull(actual);
        Assert.Equal(2, actual.Keys.Count);
    }

    /// <summary>
    /// Scenario:
    /// Update an existing presentation field
    /// Result:
    /// Presentation field are successfully updated, other fields are untouched and the updated instance returned.
    /// </summary>
    [Fact]
    public async Task UpdatePresentationFields_UpdateAnExistingPresentationField_ReturnsUpdatedInstance()
    {
        // Arrange
        int instanceOwnerPartyId = 1337;
        string instanceGuid = "20a1353e-91cf-44d6-8ff7-f68993638ffe";

        PresentationTexts presentationTexts = new PresentationTexts
        {
            Texts = new Dictionary<string, string> { { "key1", "updatedvalue1" } },
        };

        string requestUri = $"{BasePath}/{instanceOwnerPartyId}/{instanceGuid}/presentationtexts";

        HttpClient client = GetTestClient();

        string token = PrincipalUtil.GetToken(3, 1337);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        HttpRequestMessage httpRequestMessage = new HttpRequestMessage(HttpMethod.Put, requestUri)
        {
            Content = JsonContent.Create(
                presentationTexts,
                new MediaTypeHeaderValue("application/json")
            ),
        };

        // Act
        HttpResponseMessage response = await client.SendAsync(httpRequestMessage);

        string json = await response.Content.ReadAsStringAsync();
        Instance updatedInstance = JsonConvert.DeserializeObject<Instance>(json);
        Dictionary<string, string> actual = updatedInstance.PresentationTexts;

        // Assert
        Assert.Equal(2, actual.Keys.Count);
        Assert.True(actual.ContainsKey("key2"));
        Assert.Equal("updatedvalue1", actual["key1"]);
    }

    /// <summary>
    /// Scenario:
    /// Delete an existing presentation field
    /// Result:
    /// Presentation field is successfully removed, other fields are untouched and the updated instance returned.
    /// </summary>
    [Fact]
    public async Task UpdatePresentationFields_RemoveAnExistingPresentationField_ReturnsUpdatedInstance()
    {
        // Arrange
        int instanceOwnerPartyId = 1337;
        string instanceGuid = "20a1353e-91cf-44d6-8ff7-f68993638ffe";

        const string removedKey = "key1";

        PresentationTexts presentationTexts = new PresentationTexts
        {
            Texts = new Dictionary<string, string> { { removedKey, string.Empty } },
        };

        string requestUri = $"{BasePath}/{instanceOwnerPartyId}/{instanceGuid}/presentationtexts";

        HttpClient client = GetTestClient();

        string token = PrincipalUtil.GetToken(3, 1337);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        HttpRequestMessage httpRequestMessage = new HttpRequestMessage(HttpMethod.Put, requestUri)
        {
            Content = JsonContent.Create(
                presentationTexts,
                new MediaTypeHeaderValue("application/json")
            ),
        };

        // Act
        HttpResponseMessage response = await client.SendAsync(httpRequestMessage);

        string json = await response.Content.ReadAsStringAsync();
        Instance updatedInstance = JsonConvert.DeserializeObject<Instance>(json);
        Dictionary<string, string> actual = updatedInstance.PresentationTexts;

        // Assert
        Assert.Single(actual.Keys);
        Assert.True(actual.ContainsKey("key2"));
        Assert.False(actual.ContainsKey(removedKey));
    }

    /// <summary>
    /// Scenario:
    /// Add a new presentation field to an already existing collection of presentation fields
    /// Result:
    /// Presentation field is successfully added to existing collection and the updated instance returned.
    /// </summary>
    [Fact]
    public async Task UpdatePresentationFields_AddNewPresentationFieldToExistingCollection_ReturnsUpdatedInstance()
    {
        // Arrange
        int instanceOwnerPartyId = 1337;
        string instanceGuid = "20a1353e-91cf-44d6-8ff7-f68993638ffe";

        PresentationTexts presentationTexts = new PresentationTexts
        {
            Texts = new Dictionary<string, string> { { "key3", "value3" } },
        };

        string requestUri = $"{BasePath}/{instanceOwnerPartyId}/{instanceGuid}/presentationtexts";

        HttpClient client = GetTestClient();

        string token = PrincipalUtil.GetToken(3, 1337);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        HttpRequestMessage httpRequestMessage = new HttpRequestMessage(HttpMethod.Put, requestUri)
        {
            Content = JsonContent.Create(
                presentationTexts,
                new MediaTypeHeaderValue("application/json")
            ),
        };

        // Act
        HttpResponseMessage response = await client.SendAsync(httpRequestMessage);

        string json = await response.Content.ReadAsStringAsync();
        Instance updatedInstance = JsonConvert.DeserializeObject<Instance>(json);
        Dictionary<string, string> actual = updatedInstance.PresentationTexts;

        // Assert
        Assert.Equal(3, actual.Keys.Count);
    }

    /// <summary>
    /// Scenario:
    /// Passes in null as presentation texts.
    /// Result:
    /// The existing collection is left as is, and a 400 Bad request is returned
    /// </summary>
    [Theory]
    [MemberData(nameof(GetPresentationTextsData))]
    public async Task UpdatePresentationFields_PassingNullAsPresentationTexts_Returns400(
        PresentationTexts presentationTexts
    )
    {
        // Arrange
        int instanceOwnerPartyId = 1337;
        string instanceGuid = "20a1353e-91cf-44d6-8ff7-f68993638ffe";
        string requestPutUri =
            $"{BasePath}/{instanceOwnerPartyId}/{instanceGuid}/presentationtexts";

        HttpClient client = GetTestClient();

        string token = PrincipalUtil.GetToken(3, 1337);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        HttpRequestMessage httpPutRequestMessage = new HttpRequestMessage(
            HttpMethod.Put,
            requestPutUri
        )
        {
            Content = JsonContent.Create(
                presentationTexts,
                new MediaTypeHeaderValue("application/json")
            ),
        };

        // Act
        HttpResponseMessage response = await client.SendAsync(httpPutRequestMessage);

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    public static IEnumerable<object[]> GetPresentationTextsData()
    {
        yield return new object[] { new PresentationTexts() { Texts = null } };
        yield return new object[] { null };
    }

    /// <summary>
    /// Scenario:
    /// Send a data values patch through the HTTP endpoint.
    /// Result:
    /// Data values are successfully added and the updated instance returned.
    /// </summary>
    [Fact]
    public async Task UpdateDataValues_ReturnsUpdatedInstance()
    {
        // Arrange
        var dataValues = new DataValues
        {
            Values = new Dictionary<string, string> { { "key1", "value1" }, { "key2", "value2" } },
        };

        int instanceOwnerPartyId = 1337;
        string instanceGuid = "20a1353e-91cf-44d6-8ff7-f68993638ffe";
        string requestUri = $"{BasePath}/{instanceOwnerPartyId}/{instanceGuid}/datavalues";

        HttpClient client = GetTestClient();

        string token = PrincipalUtil.GetToken(3, 1337);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        HttpRequestMessage httpRequestMessage = new HttpRequestMessage(HttpMethod.Put, requestUri)
        {
            Content = JsonContent.Create(dataValues, new MediaTypeHeaderValue("application/json")),
        };

        // Act
        HttpResponseMessage response = await client.SendAsync(httpRequestMessage);

        string json = await response.Content.ReadAsStringAsync();
        Instance updatedInstance = JsonConvert.DeserializeObject<Instance>(json);
        Dictionary<string, string> actual = updatedInstance.DataValues;

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, actual.Count);
        Assert.Equal("value1", actual["key1"]);
        Assert.Equal("value2", actual["key2"]);
    }

    /// <summary>
    /// Scenario:
    /// Passes in null as datavalue.
    /// Result:
    /// The existing collection is left as is, and a 400 Bad request is returned
    /// </summary>
    [Fact]
    public async Task UpdateDataValues_NullAndEmptyValuesInBody_ReachRepositoryUnchanged()
    {
        Guid instanceGuid = Guid.Parse("20a1353e-91cf-44d6-8ff7-f68993638ffe");
        InstanceInternal instance = await new InstanceRepositoryMock().GetOne(
            instanceGuid,
            true,
            CancellationToken.None
        );
        Mock<IInstanceRepository> repository = new(MockBehavior.Strict);
        repository
            .Setup(repo => repo.GetOne(instanceGuid, true, It.IsAny<CancellationToken>()))
            .ReturnsAsync(instance);
        Dictionary<string, string> received = null;
        repository
            .Setup(repo =>
                repo.UpdateDataValues(
                    instanceGuid,
                    It.IsAny<Dictionary<string, string>>(),
                    null,
                    null,
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback<Guid, Dictionary<string, string>, int?, int?, CancellationToken>(
                (_, values, _, _, _) => received = values
            )
            .ReturnsAsync(instance);
        HttpClient client = GetTestClient(repository);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            PrincipalUtil.GetToken(3, 1337)
        );
        StringContent content = new(
            """{"values":{"replace":"new","remove-null":null,"remove-empty":""}}""",
            Encoding.UTF8,
            "application/json"
        );

        HttpResponseMessage response = await client.PutAsync(
            $"{BasePath}/1337/{instanceGuid}/datavalues",
            content
        );

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(3, received.Count);
        Assert.Equal("new", received["replace"]);
        Assert.Null(received["remove-null"]);
        Assert.Equal(string.Empty, received["remove-empty"]);
        repository.VerifyAll();
    }

    [Theory]
    [MemberData(nameof(GetDataValuesData))]
    public async Task UpdateDataValues_PassingNullAsDataValues_Returns400(DataValues dataValues)
    {
        // Arrange
        int instanceOwnerPartyId = 1337;
        string instanceGuid = "20a1353e-91cf-44d6-8ff7-f68993638ffe";
        string requestPutUri = $"{BasePath}/{instanceOwnerPartyId}/{instanceGuid}/datavalues";

        HttpClient client = GetTestClient();

        string token = PrincipalUtil.GetToken(3, 1337);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        HttpRequestMessage httpPutRequestMessage = new HttpRequestMessage(
            HttpMethod.Put,
            requestPutUri
        )
        {
            Content = JsonContent.Create(dataValues, new MediaTypeHeaderValue("application/json")),
        };

        // Act
        HttpResponseMessage response = await client.SendAsync(httpPutRequestMessage);

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    /// <summary>
    /// Scenario:
    /// Add the value of a data field to an instance using the sync adapter scope should succeed
    /// Result:
    /// Data values are successfully added and the updated instance returned.
    /// </summary>
    [Fact]
    public async Task UpdateDataValues_NoPreviousValuesSet_WithSyncAdapterScope_ReturnsUpdatedInstance()
    {
        // Arrange
        var dataValues = new DataValues
        {
            Values = new Dictionary<string, string> { { "key1", "value1" }, { "key2", "value2" } },
        };

        int instanceOwnerPartyId = 1337;
        string instanceGuid = "20a1353e-91cf-44d6-8ff7-f68993638ffe";
        string requestUri = $"{BasePath}/{instanceOwnerPartyId}/{instanceGuid}/datavalues";

        HttpClient client = GetTestClient();

        string token = PrincipalUtil.GetOrgToken(
            "foo",
            scope: "altinn:storage/instances.syncadapter"
        );
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        HttpRequestMessage httpRequestMessage = new HttpRequestMessage(HttpMethod.Put, requestUri)
        {
            Content = JsonContent.Create(dataValues, new MediaTypeHeaderValue("application/json")),
        };

        // Act
        HttpResponseMessage response = await client.SendAsync(httpRequestMessage);

        string json = await response.Content.ReadAsStringAsync();
        Instance updatedInstance = JsonConvert.DeserializeObject<Instance>(json);
        Dictionary<string, string> actual = updatedInstance.DataValues;

        // Assert
        Assert.NotNull(actual);
        Assert.Equal(2, actual.Keys.Count);
    }

    [Fact]
    public async Task UpdateDataValues_ForwardsOnlySuppliedKeys_AndReturnsStorageSnapshot()
    {
        InstanceInternal instance = CreateInstanceForDataValuesUpdate();
        var repository = new Mock<IInstanceRepository>(MockBehavior.Strict);
        InstancesController controller = CreateControllerForDataValuesUpdate(repository, instance);
        var patch = new Dictionary<string, string>
        {
            ["dialog.id"] = "dialog-1",
            ["remove"] = null,
        };
        InstanceInternal updated = CreateInstanceForDataValuesUpdate();
        updated.DataValues = new() { ["other"] = "latest", ["dialog.id"] = "dialog-1" };
        updated.Versions = new StorageVersions(8, 12);
        repository
            .Setup(repo =>
                repo.UpdateDataValues(
                    instance.Id,
                    It.Is<Dictionary<string, string>>(values =>
                        values.Count == 2
                        && values.ContainsKey("dialog.id")
                        && values["dialog.id"] == "dialog-1"
                        && values.ContainsKey("remove")
                        && values["remove"] == null
                    ),
                    null,
                    null,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(updated);

        ActionResult<Instance> response = await controller.UpdateDataValues(
            1337,
            instance.Id,
            new DataValues { Values = patch },
            CancellationToken.None
        );

        Instance body = Assert.IsType<Instance>(
            Assert.IsType<OkObjectResult>(response.Result).Value
        );
        Assert.Equal("latest", body.DataValues["other"]);
        Assert.Equal("dialog-1", body.DataValues["dialog.id"]);
        Assert.Equal("8", controller.Response.Headers[StorageHeaders.InstanceVersion]);
        Assert.Equal("12", controller.Response.Headers[StorageHeaders.ProcessStateVersion]);
        repository.VerifyAll();
    }

    [Fact]
    public async Task UpdateDataValues_ForwardsPreconditions_AndReturns412WithCurrentVersionsOnMismatch()
    {
        InstanceInternal instance = CreateInstanceForDataValuesUpdate();
        var repository = new Mock<IInstanceRepository>(MockBehavior.Strict);
        InstancesController controller = CreateControllerForDataValuesUpdate(repository, instance);
        repository
            .Setup(repo =>
                repo.UpdateDataValues(
                    instance.Id,
                    It.IsAny<Dictionary<string, string>>(),
                    7,
                    11,
                    It.IsAny<CancellationToken>()
                )
            )
            .ThrowsAsync(new InstanceVersionMismatchException(8, 12));

        ActionResult<Instance> response = await controller.UpdateDataValues(
            1337,
            instance.Id,
            new DataValues { Values = new() { ["dialog.id"] = "dialog-1" } },
            CancellationToken.None,
            "7",
            "11"
        );

        Assert.Equal(
            StatusCodes.Status412PreconditionFailed,
            Assert.IsType<ObjectResult>(response.Result).StatusCode
        );
        Assert.Equal("8", controller.Response.Headers[StorageHeaders.InstanceVersion]);
        Assert.Equal("12", controller.Response.Headers[StorageHeaders.ProcessStateVersion]);
        repository.VerifyAll();
    }

    private static InstanceInternal CreateInstanceForDataValuesUpdate() =>
        new()
        {
            Id = Guid.Parse("4a2c62bf-b1ad-47b7-95cc-22592453311c"),
            InternalId = 42,
            InstanceOwner = new InstanceOwner { PartyId = "1337" },
            AppId = "ttd/test",
            Org = "ttd",
            Process = new ProcessState { Status = ProcessStatus.Processing },
            DataValues = new() { ["other"] = "stale" },
            Data = [],
            Versions = new StorageVersions(7, 11),
        };

    private static InstancesController CreateControllerForDataValuesUpdate(
        Mock<IInstanceRepository> repository,
        InstanceInternal instance
    )
    {
        repository
            .Setup(repo => repo.GetOne(instance.Id, true, It.IsAny<CancellationToken>()))
            .ReturnsAsync(instance);
        var authorizer = new Mock<IProcessAuthorizer>(MockBehavior.Strict);
        authorizer
            .Setup(auth => auth.AuthorizeDataValuesUpdate(instance, true))
            .ReturnsAuthorization(true);
        DefaultHttpContext httpContext = new();
        return new InstancesController(
            repository.Object,
            Mock.Of<IPartiesWithInstancesClient>(),
            NullLogger<InstancesController>.Instance,
            AuthorizationServiceFactory.Create(new Mock<IPDP>(), repository, httpContext),
            Mock.Of<IInstanceEventService>(),
            Mock.Of<IRegisterService>(),
            Mock.Of<IApplicationService>(),
            Options.Create(new GeneralSettings()),
            authorizer.Object
        )
        {
            ControllerContext = new ControllerContext { HttpContext = httpContext },
        };
    }

    public static IEnumerable<object[]> GetDataValuesData()
    {
        yield return new object[] { new DataValues() { Values = null } };
        yield return new object[] { null };
    }

    [Theory]
    [InlineData(GuardedInstanceUpdateRoute.Delete)]
    [InlineData(GuardedInstanceUpdateRoute.Complete)]
    [InlineData(GuardedInstanceUpdateRoute.Substatus)]
    [InlineData(GuardedInstanceUpdateRoute.PresentationTexts)]
    public async Task VersionBumpingInstanceUpdate_ProcessStatusConflict_ReturnsConflictWithoutEvent(
        GuardedInstanceUpdateRoute route
    )
    {
        const ProcessStatus currentStatus = ProcessStatus.Processing;

        (ActionResult<Instance> result, Mock<IInstanceEventService> instanceEventService) =
            await InvokeGuardedInstanceUpdate(
                route,
                new ProcessStatusConflictException(currentStatus)
            );

        ProblemDetails problem = await ProblemAsserts.AssertProblemAsync(
            result.Result,
            StatusCodes.Status409Conflict
        );
        Assert.Equal("process_status_conflict", problem.Type);
        Assert.Contains(
            currentStatus.ToString().ToLowerInvariant(),
            problem.Detail,
            StringComparison.Ordinal
        );
        instanceEventService.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(GuardedInstanceUpdateRoute.Delete)]
    [InlineData(GuardedInstanceUpdateRoute.Complete)]
    [InlineData(GuardedInstanceUpdateRoute.Substatus)]
    [InlineData(GuardedInstanceUpdateRoute.PresentationTexts)]
    [InlineData(GuardedInstanceUpdateRoute.DataValues)]
    public async Task InstanceUpdate_InstanceGone_ReturnsNotFoundWithoutEvent(
        GuardedInstanceUpdateRoute route
    )
    {
        const string message = "Instance was not found.";

        (ActionResult<Instance> result, Mock<IInstanceEventService> instanceEventService) =
            await InvokeGuardedInstanceUpdate(route, new InstanceNotFoundException(message));

        ProblemDetails problem = await ProblemAsserts.AssertProblemAsync(
            result.Result,
            StatusCodes.Status404NotFound
        );
        Assert.Equal("instance_not_found", problem.Type);
        Assert.Equal(message, problem.Detail);
        instanceEventService.VerifyNoOtherCalls();
    }

    private static async Task<(
        ActionResult<Instance> Result,
        Mock<IInstanceEventService> InstanceEventService
    )> InvokeGuardedInstanceUpdate(GuardedInstanceUpdateRoute route, Exception updateFailure)
    {
        const int partyId = 1337;
        Guid instanceGuid = Guid.NewGuid();
        Instance instance = TestData.Instance_1_1.Clone();
        instance.Id = $"{partyId}/{instanceGuid}";
        instance.Org = "tdd";
        instance.AppId = "tdd/test-app";
        instance.Status ??= new InstanceStatus();
        instance.CompleteConfirmations = [];
        InstanceInternal internalInstance = InstanceInternalTestFactory.Create(
            instance,
            [],
            InternalId: 42,
            versions: new StorageVersions(7, 11)
        );
        Mock<IInstanceRepository> repository = new();
        repository
            .Setup(instanceRepository =>
                instanceRepository.GetOne(
                    instanceGuid,
                    It.IsAny<bool>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(internalInstance);
        repository
            .Setup(instanceRepository =>
                instanceRepository.Update(
                    It.IsAny<InstanceInternal>(),
                    It.IsAny<List<string>>(),
                    It.IsAny<int?>(),
                    It.IsAny<int?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ThrowsAsync(updateFailure);
        repository
            .Setup(instanceRepository =>
                instanceRepository.UpdateDataValues(
                    instanceGuid,
                    It.IsAny<Dictionary<string, string>>(),
                    It.IsAny<int?>(),
                    It.IsAny<int?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ThrowsAsync(updateFailure);
        Mock<IInstanceEventService> instanceEventService = new(MockBehavior.Strict);
        Mock<IApplicationService> applicationService = new();
        applicationService
            .Setup(service => service.GetApplicationOrErrorAsync(internalInstance.AppId))
            .ReturnsAsync((new Application { Id = internalInstance.AppId }, null));
        Mock<IProcessAuthorizer> processAuthorizer = new(MockBehavior.Strict);
        processAuthorizer
            .Setup(authorizer => authorizer.AuthorizePresentationTextsUpdate(internalInstance))
            .ReturnsAuthorization(true);
        processAuthorizer
            .Setup(authorizer => authorizer.AuthorizeDataValuesUpdate(internalInstance, true))
            .ReturnsAuthorization(true);
        DefaultHttpContext httpContext = new()
        {
            User = new ClaimsPrincipal(
                new ClaimsIdentity(
                    [
                        new Claim(AltinnCoreClaimTypes.Org, internalInstance.Org),
                        new Claim(AltinnCoreClaimTypes.OrgNumber, "111111111"),
                    ],
                    "test"
                )
            ),
        };
        InstancesController controller = new(
            repository.Object,
            Mock.Of<IPartiesWithInstancesClient>(),
            NullLogger<InstancesController>.Instance,
            AuthorizationServiceFactory.Create(
                new Mock<IPDP>().SetupPermit(),
                repository,
                httpContext
            ),
            instanceEventService.Object,
            Mock.Of<IRegisterService>(),
            applicationService.Object,
            Options.Create(new GeneralSettings { Hostname = "https://storage.test" }),
            processAuthorizer.Object
        )
        {
            ControllerContext = new ControllerContext { HttpContext = httpContext },
        };

        ActionResult<Instance> result = route switch
        {
            GuardedInstanceUpdateRoute.Delete => await controller.Delete(
                partyId,
                instanceGuid,
                hard: false,
                CancellationToken.None
            ),
            GuardedInstanceUpdateRoute.Complete => await controller.AddCompleteConfirmation(
                partyId,
                instanceGuid,
                CancellationToken.None
            ),
            GuardedInstanceUpdateRoute.Substatus => await controller.UpdateSubstatus(
                partyId,
                instanceGuid,
                new Substatus { Label = "blocked" },
                CancellationToken.None
            ),
            GuardedInstanceUpdateRoute.PresentationTexts =>
                await controller.UpdatePresentationTexts(
                    partyId,
                    instanceGuid,
                    new PresentationTexts
                    {
                        Texts = new Dictionary<string, string> { ["blocked"] = "value" },
                    },
                    CancellationToken.None
                ),
            GuardedInstanceUpdateRoute.DataValues => await controller.UpdateDataValues(
                partyId,
                instanceGuid,
                new DataValues
                {
                    Values = new Dictionary<string, string> { ["blocked"] = "value" },
                },
                CancellationToken.None
            ),
            _ => throw new ArgumentOutOfRangeException(nameof(route), route, null),
        };

        return (result, instanceEventService);
    }

    private TestTelemetry _testTelemetry;

    private RequestTracker _requestTracker;

    private HttpClient GetTestClient(
        Mock<IInstanceRepository> repositoryMock = null,
        Mock<IRegisterService> registerService = null,
        Mock<IApplicationService> applicationService = null,
        Mock<IPartiesWithInstancesClient> partiesWithInstancesClient = null,
        Mock<IPDP> pdpMock = null,
        Mock<ILogger<InstancesController>> loggerMock = null
    )
    {
        // No setup required for these services. They are not in use by the InstanceController
        Mock<IKeyVaultClientWrapper> keyVaultWrapper = new Mock<IKeyVaultClientWrapper>();
        Mock<IMessageBus> busMock = new Mock<IMessageBus>();

        var factory = _factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureTestServices(services =>
            {
                services.AddMockRepositories();

                if (repositoryMock != null)
                {
                    services.AddSingleton(repositoryMock.Object);
                }

                if (registerService != null)
                {
                    services.AddSingleton(registerService.Object);
                }

                if (applicationService != null)
                {
                    services.AddSingleton(applicationService.Object);
                }

                services.AddSingleton(keyVaultWrapper.Object);

                services.AddSingleton<
                    IPartiesWithInstancesClient,
                    PartiesWithInstancesClientMock
                >();

                if (partiesWithInstancesClient != null)
                {
                    services.AddSingleton(partiesWithInstancesClient.Object);
                }
                services.AddSingleton<IPDP, PepWithPDPAuthorizationMockSI>();

                if (pdpMock != null)
                {
                    services.AddSingleton(pdpMock.Object);
                }

                if (loggerMock != null)
                {
                    services.AddSingleton(loggerMock.Object);
                }

                services.AddSingleton<
                    IPostConfigureOptions<JwtCookieOptions>,
                    JwtCookiePostConfigureOptionsStub
                >();
                services.AddSingleton<IPublicSigningKeyProvider, PublicSigningKeyProviderMock>();
                services.AddSingleton(busMock.Object);
            });
        });

        var client = factory.CreateClient();

        _testTelemetry = factory.Services.GetRequiredService<TestTelemetry>();
        _requestTracker = factory.Services.GetRequiredService<RequestTracker>();

        return client;
    }
}
