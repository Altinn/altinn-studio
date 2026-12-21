using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Altinn.App.Core.Features;
using Altinn.App.Core.Internal.Auth;
using Altinn.App.Core.Internal.Profile;
using Altinn.App.Core.Internal.Registers;
using Altinn.App.Tests.Common.Auth;
using Altinn.Platform.Profile.Models;
using Altinn.Platform.Register.Enums;
using Altinn.Platform.Register.Models;
using Altinn.Platform.Storage.Interface.Models;
using App.IntegrationTests.Mocks.Services;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Xunit.Abstractions;

namespace Altinn.App.Api.Tests.Controllers;

public partial class HomeControllerTestNationalIdentityNumberMasking : ApiTestBase
{
    private const string Org = "tdd";
    private const string App = "contributer-restriction";

    private const int UserId = 1337;
    private const int UserPartyId = 501337;
    private const string UserNationalIdentityNumber = "01039012345";
    private const string UserNationalIdentityNumberMasked = "010390*****";

    // A person who has delegated access to user 1337, from the register test data
    private const int OtherPersonPartyId = 510001;
    private const string OtherPersonNationalIdentityNumber = "01899699552";
    private const string OtherPersonNationalIdentityNumberMasked = "018996*****";

    private const int OrganisationPartyId = 500000;
    private const string OrganisationNumber = "897069650";

    private readonly Mock<IAuthorizationClient> _authorizationClientMock = new(MockBehavior.Strict);

    public HomeControllerTestNationalIdentityNumberMasking(ITestOutputHelper outputHelper)
        : base(outputHelper)
    {
        OverrideServicesForAllTests = (services) =>
        {
            services.AddSingleton(_authorizationClientMock.Object);
            services.AddSingleton(
                AppFilesMutationHook.ApplicationMetadata(appMetadata =>
                {
                    appMetadata.PartyTypesAllowed = new PartyTypesAllowed
                    {
                        Person = true,
                        Organisation = true,
                        SubUnit = true,
                        BankruptcyEstate = true,
                    };
                })
            );
        };

        // The page asks the CDN for the service owner's name and logo
        SendAsync = _ =>
            Task.FromResult(
                new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"orgs":{}}""", System.Text.Encoding.UTF8, "application/json"),
                }
            );

        _authorizationClientMock
            .Setup(a => a.GetPartyList(It.IsAny<StorageAuthenticationMethod?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                new List<Party>
                {
                    new()
                    {
                        PartyId = UserPartyId,
                        PartyTypeName = PartyType.Person,
                        Name = "Sophie Salt",
                        SSN = UserNationalIdentityNumber,
                    },
                    new()
                    {
                        PartyId = OtherPersonPartyId,
                        PartyTypeName = PartyType.Person,
                        Name = "Pengelens Partner",
                        SSN = OtherPersonNationalIdentityNumber,
                    },
                    new()
                    {
                        PartyId = OrganisationPartyId,
                        PartyTypeName = PartyType.Organisation,
                        Name = "DDG Fitness",
                        OrgNumber = OrganisationNumber,
                    },
                }
            );
    }

    [Fact]
    public async Task Index_MasksTheUsersOwnNationalIdentityNumber()
    {
        using var client = GetRootedUserClient(Org, App, UserId, UserPartyId);

        var html = await GetPage(client);
        var globalData = ReadGlobalData(html);

        Assert.DoesNotContain(UserNationalIdentityNumber, html);
        Assert.Equal(UserNationalIdentityNumberMasked, (string?)globalData["userProfile"]?["party"]?["ssn"]);
        Assert.Equal(UserNationalIdentityNumberMasked, (string?)globalData["selectedParty"]?["ssn"]);
    }

    [Fact]
    public async Task Index_MasksTheSelectedPartysNationalIdentityNumber_WhenTheUserActsForAnotherPerson()
    {
        using var client = GetRootedUserClient(Org, App, UserId, UserPartyId);
        client.DefaultRequestHeaders.Add("Cookie", $"AltinnPartyId={OtherPersonPartyId}");

        var html = await GetPage(client);
        var globalData = ReadGlobalData(html);

        Assert.Equal(OtherPersonPartyId, (int?)globalData["selectedParty"]?["partyId"]);
        Assert.DoesNotContain(OtherPersonNationalIdentityNumber, html);
        Assert.DoesNotContain(UserNationalIdentityNumber, html);
        Assert.Equal(OtherPersonNationalIdentityNumberMasked, (string?)globalData["selectedParty"]?["ssn"]);
        Assert.Equal(UserNationalIdentityNumberMasked, (string?)globalData["userProfile"]?["party"]?["ssn"]);
    }

    [Fact]
    public async Task Index_KeepsTheOrganisationNumber_WhenTheUserActsForAnOrganisation()
    {
        using var client = GetRootedUserClient(Org, App, UserId, UserPartyId);
        client.DefaultRequestHeaders.Add("Cookie", $"AltinnPartyId={OrganisationPartyId}");

        var html = await GetPage(client);
        var globalData = ReadGlobalData(html);

        Assert.Equal(OrganisationPartyId, (int?)globalData["selectedParty"]?["partyId"]);
        Assert.Equal(OrganisationNumber, (string?)globalData["selectedParty"]?["orgNumber"]);
        Assert.DoesNotContain(UserNationalIdentityNumber, html);
    }

    [Fact]
    public async Task Index_MasksLikeTheProfileAndCurrentPartyEndpoints()
    {
        // The register test data has no person details, so the other person's party gets them here
        var partyClient = new Mock<IAltinnPartyClient>();
        partyClient
            .Setup(p =>
                p.GetParty(OtherPersonPartyId, It.IsAny<StorageAuthenticationMethod?>(), It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(
                new Party
                {
                    PartyId = OtherPersonPartyId,
                    PartyTypeName = PartyType.Person,
                    Name = "Pengelens Partner",
                    SSN = OtherPersonNationalIdentityNumber,
                    Person = new Person
                    {
                        SSN = OtherPersonNationalIdentityNumber,
                        Name = "Pengelens Partner",
                        FirstName = "Pengelens",
                        LastName = "Partner",
                    },
                }
            );
        using var client = GetRootedUserClient(
            Org,
            App,
            UserId,
            UserPartyId,
            configureServices: services => services.AddSingleton(partyClient.Object)
        );
        client.DefaultRequestHeaders.Add("Cookie", $"AltinnPartyId={OtherPersonPartyId}");

        var globalData = ReadGlobalData(await GetPage(client));
        var profile = await GetJson(client, $"{Org}/{App}/api/v1/profile/user");
        var currentParty = await GetJson(
            client,
            $"{Org}/{App}/api/authorization/parties/current?returnPartyObject=true"
        );

        Assert.Equal(OtherPersonNationalIdentityNumberMasked, (string?)globalData["selectedParty"]?["person"]?["ssn"]);

        // The page leaves out null properties and the endpoints write them, so compare without them
        Assert.Equal(WithoutNulls(profile).ToJsonString(), WithoutNulls(globalData["userProfile"]).ToJsonString());
        Assert.Equal(
            WithoutNulls(currentParty).ToJsonString(),
            WithoutNulls(globalData["selectedParty"]).ToJsonString()
        );
    }

    [Fact]
    public async Task Index_LeavesTheProfileThatTheServerHoldsUnmasked()
    {
        // A profile client that hands out the same object every time, as a cache does
        var cachedPerson = new Person { SSN = UserNationalIdentityNumber, Name = "Sophie Salt" };
        var cachedParty = new Party
        {
            PartyId = UserPartyId,
            PartyTypeName = PartyType.Person,
            Name = "Sophie Salt",
            SSN = UserNationalIdentityNumber,
            Person = cachedPerson,
        };
        var cachedProfile = new UserProfile
        {
            UserId = UserId,
            PartyId = UserPartyId,
            UserName = "SophieDDG",
            Party = cachedParty,
            ProfileSettingPreference = new ProfileSettingPreference { DoNotPromptForParty = true },
        };
        var profileClient = new Mock<IProfileClient>();
        profileClient
            .Setup(p =>
                p.GetUserProfile(UserId, It.IsAny<StorageAuthenticationMethod?>(), It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(cachedProfile);

        using var client = GetRootedUserClient(
            Org,
            App,
            UserId,
            UserPartyId,
            configureServices: services => services.AddSingleton(profileClient.Object)
        );

        var html = await GetPage(client);
        var globalData = ReadGlobalData(html);

        Assert.DoesNotContain(UserNationalIdentityNumber, html);
        Assert.Equal(UserNationalIdentityNumberMasked, (string?)globalData["userProfile"]?["party"]?["person"]?["ssn"]);
        Assert.Same(cachedParty, cachedProfile.Party);
        Assert.Same(cachedPerson, cachedParty.Person);
        Assert.Equal(UserNationalIdentityNumber, cachedParty.SSN);
        Assert.Equal(UserNationalIdentityNumber, cachedPerson.SSN);
    }

    [Fact]
    public async Task Index_ForAServiceOwner_HasNoProfileAndTheServiceOwnersOrganisation()
    {
        // The PDF generator loads the page with a service owner token
        var partyClient = new Mock<IAltinnPartyClient>();
        partyClient
            .Setup(p =>
                p.LookupParty(
                    It.Is<PartyLookup>(lookup => lookup.OrgNo == TestAuthentication.DefaultOrgNumber),
                    It.IsAny<StorageAuthenticationMethod?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(
                new Party
                {
                    PartyId = 5001337,
                    PartyTypeName = PartyType.Organisation,
                    Name = "Testdepartementet",
                    OrgNumber = TestAuthentication.DefaultOrgNumber,
                }
            );
        using var client = GetRootedOrgClient(
            Org,
            App,
            configureServices: services => services.AddSingleton(partyClient.Object)
        );

        var globalData = ReadGlobalData(await GetPage(client));

        Assert.Null(globalData["userProfile"]);
        Assert.Equal(TestAuthentication.DefaultOrgNumber, (string?)globalData["selectedParty"]?["orgNumber"]);
    }

    private async Task<string> GetPage(HttpClient client)
    {
        using var response = await client.GetAsync($"{Org}/{App}/");
        var html = await response.Content.ReadAsStringAsync();
        OutputHelper.WriteLine($"Status: {response.StatusCode}, Location: {response.Headers.Location}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return html;
    }

    private static async Task<JsonNode> GetJson(HttpClient client, string url)
    {
        using var response = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonNode.Parse(await response.Content.ReadAsStringAsync())
            ?? throw new InvalidOperationException($"{url} returned no JSON");
    }

    private static JsonNode WithoutNulls(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject jsonObject:
                var copy = new JsonObject();
                foreach (var (name, value) in jsonObject.OrderBy(property => property.Key, StringComparer.Ordinal))
                {
                    if (value is not null)
                    {
                        copy[name] = WithoutNulls(value);
                    }
                }
                return copy;
            case JsonArray jsonArray:
                return new JsonArray([.. jsonArray.Select(item => item is null ? null : WithoutNulls(item))]);
            case null:
                throw new InvalidOperationException("Expected a JSON value");
            default:
                return node.DeepClone();
        }
    }

    private static JsonNode ReadGlobalData(string html)
    {
        var match = GlobalDataRegex().Match(html);
        Assert.True(match.Success, "The page has no window.altinnAppGlobalData");
        return JsonNode.Parse(match.Groups["json"].Value)
            ?? throw new InvalidOperationException("window.altinnAppGlobalData is not JSON");
    }

    [GeneratedRegex(@"window\.altinnAppGlobalData = (?<json>.*);\s*$", RegexOptions.Multiline)]
    private static partial Regex GlobalDataRegex();
}
