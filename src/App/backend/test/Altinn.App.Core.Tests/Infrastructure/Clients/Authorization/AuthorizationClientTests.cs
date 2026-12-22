using System.Net;
using System.Security.Claims;
using System.Text.Json;
using Altinn.App.Core.Configuration;
using Altinn.App.Core.Constants;
using Altinn.App.Core.Features;
using Altinn.App.Core.Infrastructure.Clients.Authorization;
using Altinn.App.Core.Internal.Auth;
using Altinn.App.Core.Models;
using Altinn.App.Core.Tests.TestUtils;
using Altinn.App.PlatformServices.Tests.Mocks;
using Altinn.Authorization.ABAC.Xacml.JsonProfile;
using Altinn.Common.PEP.Interfaces;
using Altinn.Platform.Register.Enums;
using Altinn.Platform.Register.Models;
using Altinn.Platform.Storage.Interface.Models;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Options;
using Moq;

namespace Altinn.App.Core.Tests.Infrastructure.Clients.Authorization;

public class AuthorizationClientTests
{
    [Fact]
    public async Task AuthorizeActions_returns_dictionary_with_one_action_denied()
    {
        TelemetrySink telemetrySink = new();
        Mock<IPDP> pdpMock = new();
        Mock<HttpContextAccessor> httpContextAccessorMock = new();
        Mock<HttpClient> httpClientMock = new();
        Mock<IOptionsMonitor<AppSettings>> appSettingsMock = new();
        var pdpResponse = GetXacmlJsonRespons("one-action-denied");
        pdpMock
            .Setup(s => s.GetDecisionForRequest(It.IsAny<XacmlJsonRequestRoot>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(pdpResponse);
        AuthorizationClient client = CreateClient(
            pdpMock.Object,
            httpContextAccessorMock.Object,
            httpClientMock.Object,
            telemetrySink.Object
        );

        var claimsPrincipal = GetClaims("1337");

        var instance = new Instance()
        {
            Id = "1337/1dd16477-187b-463c-8adf-592c7fa78459",
            Org = "tdd",
            InstanceOwner = new InstanceOwner() { PartyId = "1337" },
            AppId = "tdd/test-app",
            Process = new ProcessState()
            {
                CurrentTask = new ProcessElementInfo() { AltinnTaskType = AltinnTaskTypes.Data, ElementId = "Task_1" },
                EndEvent = "EndEvent_1",
            },
        };

        var expected = new Dictionary<string, bool>()
        {
            { "read", true },
            { "write", true },
            { "complete", true },
            { "lookup", false },
        };
        var actions = new List<string>() { "read", "write", "complete", "lookup" };
        var actual = await client.AuthorizeActions(instance, claimsPrincipal, actions);
        actual.Should().BeEquivalentTo(expected);

        await Verify(telemetrySink.GetSnapshot());
    }

    [Fact]
    public async Task AuthorizeActions_returns_empty_dictionary_if_no_response_from_pdp()
    {
        TelemetrySink telemetry = new();
        Mock<IPDP> pdpMock = new();
        Mock<HttpContextAccessor> httpContextAccessorMock = new();
        Mock<HttpClient> httpClientMock = new();
        pdpMock
            .Setup(s => s.GetDecisionForRequest(It.IsAny<XacmlJsonRequestRoot>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new XacmlJsonResponse());
        AuthorizationClient client = CreateClient(
            pdpMock.Object,
            httpContextAccessorMock.Object,
            httpClientMock.Object,
            telemetry.Object
        );

        var claimsPrincipal = GetClaims("1337");

        var instance = new Instance()
        {
            Id = "1337/1dd16477-187b-463c-8adf-592c7fa78459",
            Org = "tdd",
            InstanceOwner = new InstanceOwner() { PartyId = "1337" },
            AppId = "tdd/test-app",
            Process = new ProcessState()
            {
                CurrentTask = new ProcessElementInfo() { AltinnTaskType = AltinnTaskTypes.Data, ElementId = "Task_1" },
                EndEvent = "EndEvent_1",
            },
        };

        var expected = new Dictionary<string, bool>();
        var actions = new List<string>() { "read", "write", "complete", "lookup" };
        var actual = await client.AuthorizeActions(instance, claimsPrincipal, actions);
        actual.Should().BeEquivalentTo(expected);
    }

    [Fact]
    public async Task AuthorizeAction_logs_identifiers_and_no_claims_when_pdp_gives_no_decision()
    {
        var logger = new FakeLogger<AuthorizationClient>();
        Mock<IPDP> pdpMock = new();
        pdpMock
            .Setup(s => s.GetDecisionForRequest(It.IsAny<XacmlJsonRequestRoot>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new XacmlJsonResponse());
        using var httpClient = new HttpClient(new DelegatingHandlerStub());
        AuthorizationClient client = CreateClient(
            pdpMock.Object,
            new HttpContextAccessor(),
            httpClient,
            logger: logger
        );
        var instanceGuid = Guid.Parse("1dd16477-187b-463c-8adf-592c7fa78459");

        bool authorized = await client.AuthorizeAction(
            new AppIdentifier("tdd", "test-app"),
            new InstanceIdentifier(1337, instanceGuid),
            GetClaimsWithPersonalData(),
            "write",
            "Task_1"
        );

        Assert.False(authorized);
        FakeLogRecord record = Assert.Single(logger.Collector.GetSnapshot());
        Assert.Equal(LogLevel.Warning, record.Level);
        Assert.Equal("write", record.GetStructuredStateValue("altinn.authorization.action"));
        Assert.Equal("1337", record.GetStructuredStateValue("altinn.instance.owner.party.id"));
        Assert.Equal(instanceGuid.ToString(), record.GetStructuredStateValue("altinn.instance.guid"));
        Assert.Equal("Task_1", record.GetStructuredStateValue("altinn.process.task.id"));
        AssertNoClaimValues(record);
    }

    [Fact]
    public async Task AuthorizeAction_logs_no_instance_when_authorizing_instantiation_without_decision()
    {
        var logger = new FakeLogger<AuthorizationClient>();
        Mock<IPDP> pdpMock = new();
        pdpMock
            .Setup(s => s.GetDecisionForRequest(It.IsAny<XacmlJsonRequestRoot>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new XacmlJsonResponse());
        using var httpClient = new HttpClient(new DelegatingHandlerStub());
        AuthorizationClient client = CreateClient(
            pdpMock.Object,
            new HttpContextAccessor(),
            httpClient,
            logger: logger
        );

        await client.AuthorizeAction(
            new AppIdentifier("tdd", "test-app"),
            InstanceIdentifier.NoInstance,
            GetClaimsWithPersonalData(),
            "instantiate"
        );

        FakeLogRecord record = Assert.Single(logger.Collector.GetSnapshot());
        Assert.Equal("instantiate", record.GetStructuredStateValue("altinn.authorization.action"));
        Assert.Null(record.GetStructuredStateValue("altinn.instance.owner.party.id"));
        Assert.Null(record.GetStructuredStateValue("altinn.instance.guid"));
        Assert.Null(record.GetStructuredStateValue("altinn.process.task.id"));
        AssertNoClaimValues(record);
    }

    [Fact]
    public async Task AuthorizeActions_logs_identifiers_and_no_claims_when_pdp_gives_no_decision()
    {
        var logger = new FakeLogger<AuthorizationClient>();
        Mock<IPDP> pdpMock = new();
        pdpMock
            .Setup(s => s.GetDecisionForRequest(It.IsAny<XacmlJsonRequestRoot>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((XacmlJsonResponse)null!);
        using var httpClient = new HttpClient(new DelegatingHandlerStub());
        AuthorizationClient client = CreateClient(
            pdpMock.Object,
            new HttpContextAccessor(),
            httpClient,
            logger: logger
        );
        var instance = new Instance()
        {
            Id = "1337/1dd16477-187b-463c-8adf-592c7fa78459",
            Org = "tdd",
            InstanceOwner = new InstanceOwner() { PartyId = "1337" },
            AppId = "tdd/test-app",
            Process = new ProcessState() { CurrentTask = new ProcessElementInfo() { ElementId = "Task_1" } },
        };

        var result = await client.AuthorizeActions(instance, GetClaimsWithPersonalData(), ["read", "write"]);

        Assert.Empty(result);
        FakeLogRecord record = Assert.Single(logger.Collector.GetSnapshot());
        Assert.Equal(LogLevel.Warning, record.Level);
        Assert.Equal("2", record.GetStructuredStateValue("altinn.authorization.actions.count"));
        Assert.Equal("1337", record.GetStructuredStateValue("altinn.instance.owner.party.id"));
        Assert.Equal("1dd16477-187b-463c-8adf-592c7fa78459", record.GetStructuredStateValue("altinn.instance.guid"));
        Assert.Equal("Task_1", record.GetStructuredStateValue("altinn.process.task.id"));
        AssertNoClaimValues(record);
    }

    // Claim values the PDP request carries in its subject; none of them may reach the log.
    private static readonly string[] _claimValues = ["50012345", "example-username", "session-4711", "BankID"];

    private static ClaimsPrincipal GetClaimsWithPersonalData() =>
        new(
            new ClaimsIdentity(
                [
                    new Claim(AltinnUrns.UserId, "50012345", "#integer"),
                    new Claim(AltinnUrns.UserName, "example-username"),
                    new Claim(AltinnUrns.PartyId, "50012345", "#integer"),
                    new Claim(AltinnUrns.AuthenticationLevel, "3", "#integer"),
                    new Claim(AltinnUrns.AuthenticationMethod, "BankID"),
                    new Claim("jti", "session-4711"),
                ],
                "test"
            )
        );

    private static void AssertNoClaimValues(FakeLogRecord record)
    {
        foreach (string value in _claimValues)
        {
            Assert.DoesNotContain(value, record.Message, StringComparison.Ordinal);
            foreach (KeyValuePair<string, string?> pair in record.StructuredState ?? [])
            {
                Assert.DoesNotContain(value, pair.Value ?? "", StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public async Task GetPartyList_propagates_cancellation_instead_of_swallowing_it()
    {
        // GetPartyList logs and returns null on any other failure; cancellation must surface to the caller.
        using var httpClient = new HttpClient(
            new DelegatingHandlerStub(
                (_, cancellationToken) =>
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
                }
            )
        );
        AuthorizationClient client = CreateClient(new Mock<IPDP>().Object, new HttpContextAccessor(), httpClient);
        var cancelled = new CancellationToken(canceled: true);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            client.GetPartyList(cancellationToken: cancelled)
        );
    }

    [Fact]
    public async Task GetPartyList_still_returns_null_when_the_request_times_out()
    {
        // An HttpClient timeout surfaces as TaskCanceledException without the caller's token being cancelled;
        // that must keep hitting the log-and-return-null path rather than escaping as cancellation.
        using var httpClient = new HttpClient(
            new DelegatingHandlerStub((_, _) => throw new TaskCanceledException("The request timed out"))
        );
        AuthorizationClient client = CreateClient(new Mock<IPDP>().Object, new HttpContextAccessor(), httpClient);

        List<Party>? result = await client.GetPartyList(cancellationToken: CancellationToken.None);

        Assert.Null(result);
    }

    [Fact]
    public async Task GetPartyList_maps_authorized_parties_from_access_management()
    {
        Uri? requestUri = null;
        using var httpClient = new HttpClient(
            new DelegatingHandlerStub(
                (request, _) =>
                {
                    requestUri = request.RequestUri;
                    return Task.FromResult(JsonResponse(AuthorizedPartiesJson));
                }
            )
        );
        AuthorizationClient client = CreateClient(new Mock<IPDP>().Object, new HttpContextAccessor(), httpClient);

        List<Party>? parties = await client.GetPartyList();

        Assert.NotNull(requestUri);
        Assert.Equal("/accessmanagement/api/v1/enduser/authorizedparties", requestUri.AbsolutePath);
        Assert.Contains("includeInstances=true", requestUri.Query, StringComparison.Ordinal);
        // Access Management falls back to the user's profile settings for these, which would hide parties the user
        // can act for.
        Assert.Contains("includePartiesViaKeyRoles=true", requestUri.Query, StringComparison.Ordinal);
        Assert.Contains("includeSubParties=true", requestUri.Query, StringComparison.Ordinal);
        Assert.Contains("includeInactiveParties=true", requestUri.Query, StringComparison.Ordinal);

        Assert.NotNull(parties);
        Assert.Equal([501337, 500000, 500600], parties.Select(p => p.PartyId));

        Party person = parties[0];
        Assert.Equal(PartyType.Person, person.PartyTypeName);
        Assert.Equal("01039012345", person.SSN);
        Assert.Null(person.OrgNumber);
        Assert.Null(person.ChildParties);

        // The main unit only reaches its subunit through an instance delegation, so that subunit is left out.
        Party organisation = parties[1];
        Assert.Equal(PartyType.Organisation, organisation.PartyTypeName);
        Assert.Equal("897069650", organisation.OrgNumber);
        Assert.Null(organisation.SSN);
        Assert.False(organisation.OnlyHierarchyElementWithNoAccess);
        Party subunit = Assert.Single(organisation.ChildParties!);
        Assert.Equal(500001, subunit.PartyId);
        Assert.Equal("BEDR", subunit.UnitType);

        // The user has no access to this main unit themselves, but to one of its subunits.
        Party hierarchyOnly = parties[2];
        Assert.True(hierarchyOnly.OnlyHierarchyElementWithNoAccess);
        Assert.Equal(500601, Assert.Single(hierarchyOnly.ChildParties!).PartyId);
    }

    [Fact]
    public async Task GetPartyList_returns_null_when_access_management_fails()
    {
        using var httpClient = new HttpClient(
            new DelegatingHandlerStub(
                (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError))
            )
        );
        AuthorizationClient client = CreateClient(new Mock<IPDP>().Object, new HttpContextAccessor(), httpClient);

        Assert.Null(await client.GetPartyList());
    }

    [Theory]
    [InlineData(501337, true)]
    [InlineData(500001, true)]
    [InlineData(500002, false)] // Only reached through an instance delegation
    [InlineData(500600, false)] // Only listed as the parent of a subunit
    [InlineData(123, false)]
    public async Task ValidateSelectedParty_checks_the_authorized_parties(int partyId, bool expected)
    {
        using var httpClient = new HttpClient(
            new DelegatingHandlerStub((_, _) => Task.FromResult(JsonResponse(AuthorizedPartiesJson)))
        );
        AuthorizationClient client = CreateClient(new Mock<IPDP>().Object, new HttpContextAccessor(), httpClient);

        Assert.Equal(expected, await client.ValidateSelectedParty(partyId));
    }

    private static HttpResponseMessage JsonResponse(string json) =>
        new(HttpStatusCode.OK) { Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json") };

    private const string AuthorizedPartiesJson = """
        {
          "links": { "next": null },
          "data": [
            {
              "partyUuid": "2f6ee1a7-8d7b-4e1f-9a8f-1b0c3a2d4e5f",
              "partyId": 501337,
              "name": "Sophie Salt",
              "personId": "01039012345",
              "type": "Person",
              "authorizedRoles": ["PRIV"]
            },
            {
              "partyId": 500000,
              "name": "DDG Fitness AS",
              "organizationNumber": "897069650",
              "type": "Organization",
              "unitType": "AS",
              "authorizedRoles": ["DAGL"],
              "subunits": [
                {
                  "partyId": 500001,
                  "organizationNumber": "897069651",
                  "type": "Organization",
                  "unitType": "BEDR",
                  "authorizedRoles": ["DAGL"]
                },
                {
                  "partyId": 500002,
                  "organizationNumber": "897069652",
                  "type": "Organization",
                  "unitType": "BEDR",
                  "authorizedInstances": [{ "resourceId": "app_ttd_test", "instanceId": "2f6ee1a7-8d7b-4e1f-9a8f-1b0c3a2d4e50" }]
                }
              ]
            },
            {
              "partyId": 500600,
              "organizationNumber": "910000000",
              "type": "Organization",
              "unitType": "AS",
              "onlyHierarchyElementWithNoAccess": true,
              "subunits": [
                {
                  "partyId": 500601,
                  "organizationNumber": "910000001",
                  "type": "Organization",
                  "unitType": "BEDR",
                  "authorizedResources": ["app_ttd_test"]
                }
              ]
            },
            {
              "partyId": 500700,
              "organizationNumber": "920000000",
              "type": "Organization",
              "unitType": "AS",
              "authorizedInstances": [{ "resourceId": "app_ttd_test", "instanceId": "2f6ee1a7-8d7b-4e1f-9a8f-1b0c3a2d4e51" }]
            },
            {
              "partyId": 500800,
              "type": "SomethingNew",
              "authorizedRoles": ["DAGL"]
            }
          ]
        }
        """;

    [Fact]
    public Task AuthorizeAction_forwards_cancellation_token_to_pdp() =>
        AssertCancellationTokenForwardedToPdp(
            (client, cancellationToken) =>
                client.AuthorizeAction(
                    new AppIdentifier("tdd", "test-app"),
                    new InstanceIdentifier(1337, Guid.NewGuid()),
                    GetClaims("1337"),
                    "read",
                    "Task_1",
                    cancellationToken
                )
        );

    [Fact]
    public Task AuthorizeActions_forwards_cancellation_token_to_pdp() =>
        AssertCancellationTokenForwardedToPdp(
            (client, cancellationToken) =>
                client.AuthorizeActions(
                    new Instance
                    {
                        Id = "1337/1dd16477-187b-463c-8adf-592c7fa78459",
                        Org = "tdd",
                        AppId = "tdd/test-app",
                        InstanceOwner = new InstanceOwner { PartyId = "1337" },
                        Process = new ProcessState { CurrentTask = new ProcessElementInfo { ElementId = "Task_1" } },
                    },
                    GetClaims("1337"),
                    ["read", "write"],
                    cancellationToken
                )
        );

    [Fact]
    public Task GetKeyRoleOrganizationParties_forwards_cancellation_token_to_pdp() =>
        AssertCancellationTokenForwardedToPdp(
            (client, cancellationToken) => client.GetKeyRoleOrganizationParties(1337, ["123456789"], cancellationToken)
        );

    private static async Task AssertCancellationTokenForwardedToPdp(
        Func<AuthorizationClient, CancellationToken, Task> act
    )
    {
        using var cts = new CancellationTokenSource();
        Mock<IPDP> pdpMock = new(MockBehavior.Strict);
        pdpMock
            .Setup(p => p.GetDecisionForRequest(It.IsAny<XacmlJsonRequestRoot>(), cts.Token))
            .ReturnsAsync(new XacmlJsonResponse());
        using var httpClient = new HttpClient(new DelegatingHandlerStub());
        AuthorizationClient client = CreateClient(pdpMock.Object, new HttpContextAccessor(), httpClient);

        await act(client, cts.Token);

        pdpMock.Verify(p => p.GetDecisionForRequest(It.IsAny<XacmlJsonRequestRoot>(), cts.Token), Times.Once);
    }

    private static AuthorizationClient CreateClient(
        IPDP pdp,
        IHttpContextAccessor httpContextAccessor,
        HttpClient httpClient,
        Telemetry? telemetry = null,
        ILogger<AuthorizationClient>? logger = null
    )
    {
        // Valid JWT format required by JwtToken.Parse
        const string validJwtToken =
            "eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9.eyJzdWIiOiIxMjM0NTY3ODkwIiwibmFtZSI6IkpvaG4gRG9lIiwiaWF0IjoxNTE2MjM5MDIyfQ.SflKxwRJSMeKKF2QT4fwpMeJf36POk6yJV_adQssw5c";
        var authTokenResolver = new Mock<IAuthenticationTokenResolver>();
        authTokenResolver
            .Setup(s => s.GetAccessToken(It.IsAny<AuthenticationMethod>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(JwtToken.Parse(validJwtToken));

        var services = new ServiceCollection();
        services.AddSingleton(httpContextAccessor);
        services.AddSingleton(authTokenResolver.Object);
        services.AddSingleton(pdp);
        services.AddSingleton(logger ?? NullLogger<AuthorizationClient>.Instance);
        services.AddSingleton<IOptionsMonitor<PlatformSettings>>(
            new TestOptionsMonitor<PlatformSettings>(TestRuntimeConfiguration.PlatformSettings())
        );
        if (telemetry != null)
            services.AddSingleton(telemetry);
        var serviceProvider = services.BuildServiceProvider();

        return new AuthorizationClient(httpClient, serviceProvider);
    }

    private static ClaimsPrincipal GetClaims(string partyId)
    {
        return new ClaimsPrincipal(
            new List<ClaimsIdentity>()
            {
                new(
                    new List<Claim>
                    {
                        new(AltinnUrns.PartyId, partyId, "#integer"),
                        new(AltinnUrns.AuthenticationLevel, "3", "#integer"),
                    }
                ),
            }
        );
    }

    private static XacmlJsonResponse GetXacmlJsonRespons(string filename)
    {
        var xacmlJesonRespons = File.ReadAllText(
            Path.Join(
                PathUtils.GetCoreTestsPath(),
                "Infrastructure",
                "Clients",
                "Authorization",
                "TestData",
                $"{filename}.json"
            )
        );
        var response = JsonSerializer.Deserialize<XacmlJsonResponse>(xacmlJesonRespons);
        Assert.NotNull(response);
        return response;
    }
}
