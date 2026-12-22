using System.Net;
using System.Text;
using Altinn.App.Core.Features;
using Altinn.App.Core.Helpers;
using Altinn.App.Core.Internal.Registers;
using Altinn.Authorization.ABAC.Xacml.JsonProfile;
using Altinn.Common.PEP.Interfaces;
using Altinn.Platform.Register.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Moq;
using Xunit.Abstractions;

namespace Altinn.App.Api.Tests.Controllers;

public class InstancesController_PersonalDataLoggingTests : ApiTestBase
{
    private const string Org = "tdd";
    private const string App = "contributer-restriction";
    private const string PersonNumber = "07076512345";
    private const string Username = "hidden.person@example.com";
    private const string ExternalIdentifier = "urn:altinn:person:identifier-no:07076512345";
    private const string OrganisationNumber = "310000001";
    private const string OrganisationUrn = "urn:altinn:organization:identifier-no:310000001";

    private readonly Mock<IAltinnPartyClient> _partyClient = new(MockBehavior.Strict);

    public InstancesController_PersonalDataLoggingTests(ITestOutputHelper outputHelper)
        : base(outputHelper)
    {
        // Register answers with an error body that repeats the number it was asked for.
        _partyClient
            .Setup(c =>
                c.LookupParty(
                    It.IsAny<PartyLookup>(),
                    It.IsAny<StorageAuthenticationMethod?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ThrowsAsync(new PlatformHttpException(HttpStatusCode.BadGateway, $"Register failed for {PersonNumber}"));
        _partyClient
            .Setup(c => c.GetPartyIdByUrn(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((int?)null);
        OverrideServicesForAllTests = services =>
        {
            services.RemoveAll<IAltinnPartyClient>();
            services.AddSingleton(_partyClient.Object);
        };
    }

    public static TheoryData<string, string, string, string, string?, string> FailedLookups =>
        new()
        {
            { "instances", "personNumber", PersonNumber, "personNumber", null, "BadGateway" },
            { "instances/create", "personNumber", PersonNumber, "personNumber", null, "BadGateway" },
            { "instances", "username", Username, "username", null, "BadRequest" },
            { "instances/create", "username", Username, "username", null, "BadRequest" },
            { "instances", "externalIdentifier", ExternalIdentifier, "externalIdentifier", null, "BadRequest" },
            { "instances/create", "externalIdentifier", ExternalIdentifier, "externalIdentifier", null, "BadRequest" },
            {
                "instances/create",
                "organisationNumber",
                OrganisationNumber,
                "organisationNumber",
                OrganisationNumber,
                "BadGateway"
            },
            {
                "instances/create",
                "externalIdentifier",
                OrganisationUrn,
                "externalIdentifier",
                OrganisationUrn,
                "BadRequest"
            },
            // A line break in the request, escaped here as in its JSON, doesn't start a line of its own in the log.
            {
                "instances/create",
                "externalIdentifier",
                OrganisationUrn + "\\nforged",
                "externalIdentifier",
                OrganisationUrn + "forged",
                "BadRequest"
            },
        };

    [Theory]
    [InlineData(PersonNumber + "x")]
    [InlineData(Username)]
    public async Task PartyIdThatIsNotANumber_IsAClientErrorWithoutALog(string partyId)
    {
        using HttpClient client = GetRootedOrgClient(Org, App);
        using var content = new StringContent(
            $$"""{ "instanceOwner": { "partyId": "{{partyId}}" } }""",
            Encoding.UTF8,
            "application/json"
        );

        using var response = await client.PostAsync($"{Org}/{App}/instances/create", content);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        IReadOnlyList<FakeLogRecord> records = Services.GetRequiredService<FakeLogCollector>().GetSnapshot();
        AssertNoRecordContains(records, PersonNumber);
        AssertNoRecordContains(records, "hidden.person");
    }

    [Theory]
    [MemberData(nameof(FailedLookups))]
    public async Task FailedPartyLookup_LogsTheLookupKindStatusAndOrganisationButNoPerson(
        string endpoint,
        string ownerField,
        string value,
        string expectedKind,
        string? expectedIdentifier,
        string expectedStatus
    )
    {
        using HttpClient client = GetRootedOrgClient(Org, App);
        using var content = new StringContent(
            $$"""{ "instanceOwner": { "{{ownerField}}": "{{value}}" } }""",
            Encoding.UTF8,
            "application/json"
        );

        using var response = await client.PostAsync($"{Org}/{App}/{endpoint}", content);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        IReadOnlyList<FakeLogRecord> records = Services.GetRequiredService<FakeLogCollector>().GetSnapshot();
        FakeLogRecord warning = Assert.Single(records, r => r.Message.StartsWith("Failed to lookup party by"));
        Assert.Equal(LogLevel.Warning, warning.Level);
        Assert.Null(warning.Exception);
        Assert.Contains(
            new KeyValuePair<string, string?>(Telemetry.InternalLabels.InstanceOwnerLookupKind, expectedKind),
            warning.StructuredState!
        );
        Assert.Contains(
            new KeyValuePair<string, string?>(
                Telemetry.InternalLabels.InstanceOwnerLookupIdentifier,
                expectedIdentifier
            ),
            warning.StructuredState!
        );
        Assert.Contains(
            new KeyValuePair<string, string?>(Telemetry.InternalLabels.ErrorType, expectedStatus),
            warning.StructuredState!
        );
        AssertNoRecordContains(records, PersonNumber);
        AssertNoRecordContains(records, "hidden.person");
    }

    [Fact]
    public async Task UnauthorizedPartyLookup_LogsTheLookupKindAndPartyId()
    {
        var registerClient = new Mock<IRegisterClient>();
        registerClient
            .Setup(c =>
                c.GetPartyUnchecked(
                    It.IsAny<int>(),
                    It.IsAny<StorageAuthenticationMethod?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ThrowsAsync(new ServiceException(HttpStatusCode.Unauthorized, "Unauthorized"));
        OverrideServicesForThisTest = services =>
        {
            services.RemoveAll<IRegisterClient>();
            services.AddSingleton(registerClient.Object);
        };
        using HttpClient client = GetRootedOrgClient(Org, App);
        using var content = new StringContent(
            """{ "instanceOwner": { "partyId": "501337" } }""",
            Encoding.UTF8,
            "application/json"
        );

        using var response = await client.PostAsync($"{Org}/{App}/instances/create", content);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        IReadOnlyList<FakeLogRecord> records = Services.GetRequiredService<FakeLogCollector>().GetSnapshot();
        FakeLogRecord warning = Assert.Single(records, r => r.Message.StartsWith("Party lookup by"));
        Assert.Equal("Party lookup by partyId 501337 returned Unauthorized (401)", warning.Message);
        Assert.Contains(
            new KeyValuePair<string, string?>(Telemetry.InternalLabels.InstanceOwnerLookupKind, "partyId"),
            warning.StructuredState!
        );
        Assert.Contains(
            new KeyValuePair<string, string?>(Telemetry.InternalLabels.InstanceOwnerLookupIdentifier, "501337"),
            warning.StructuredState!
        );
    }

    [Fact]
    public async Task MissingAuthorizationDecision_LogsTheActionAndPartyButNotTheRequest()
    {
        var pdp = new Mock<IPDP>();
        pdp.Setup(p => p.GetDecisionForRequest(It.IsAny<XacmlJsonRequestRoot>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new XacmlJsonResponse { Response = null });
        OverrideServicesForThisTest = services =>
        {
            services.RemoveAll<IPDP>();
            services.AddSingleton(pdp.Object);
            // The test host records only warnings and errors unless a test asks for more.
            services.Configure<FakeLogCollectorOptions>(options => options.FilteredLevels.Clear());
        };
        using HttpClient client = GetRootedUserClient(Org, App, userId: 1337, partyId: 501337);
        using var content = new StringContent(
            """{ "instanceOwner": { "partyId": "501337" } }""",
            Encoding.UTF8,
            "application/json"
        );

        using var response = await client.PostAsync($"{Org}/{App}/instances/create", content);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        IReadOnlyList<FakeLogRecord> records = Services.GetRequiredService<FakeLogCollector>().GetSnapshot();
        FakeLogRecord record = Assert.Single(records, r => r.Message.StartsWith("Authorization of action"));
        Assert.Equal(
            "Authorization of action instantiate for instance owner 501337 and instance (null) got no decision",
            record.Message
        );
        Assert.Contains(
            new KeyValuePair<string, string?>(Telemetry.Labels.InstanceOwnerPartyId, "501337"),
            record.StructuredState!
        );
        AssertNoRecordContains(records, "AccessSubject");
        AssertNoRecordContains(records, "urn:altinn:userid");
    }

    private static void AssertNoRecordContains(IReadOnlyList<FakeLogRecord> records, string value)
    {
        foreach (FakeLogRecord record in records)
        {
            Assert.DoesNotContain(value, record.Message, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(value, record.Exception?.ToString() ?? "", StringComparison.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, string?> pair in record.StructuredState ?? [])
            {
                Assert.DoesNotContain(value, pair.Value ?? "", StringComparison.OrdinalIgnoreCase);
            }
        }
    }
}
