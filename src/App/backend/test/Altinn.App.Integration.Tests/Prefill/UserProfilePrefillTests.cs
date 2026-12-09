using System.Net;
using System.Text.Json;
using Altinn.App.Api.Models;
using Altinn.Platform.Profile.Models;
using Altinn.Platform.Storage.Interface.Models;
using Xunit.Abstractions;

namespace Altinn.App.Integration.Tests.Prefill;

[Trait("Category", "Integration")]
public class UserProfilePrefillTests(ITestOutputHelper output, AppFixtureClassFixture classFixture)
    : IClassFixture<AppFixtureClassFixture>
{
    [Fact]
    public async Task Instantiation_PrefillsTheFormFromTheProfileOfTheUserWhoInstantiated()
    {
        await using var fixtureScope = await classFixture.Get(output, TestApps.Basic, scenario: "user-profile-prefill");
        var fixture = fixtureScope.Fixture;
        string token = await fixture.Auth.GetUserToken(userId: 1337);

        using var instantiationResponse = await fixture.Instances.PostSimplified(
            token,
            new InstantiationInstance { InstanceOwner = new InstanceOwner { PartyId = "501337" } }
        );
        using var instance = await instantiationResponse.Read<Instance>();
        Assert.Equal(HttpStatusCode.Created, instance.Response.StatusCode);

        using var profileResponse = await fixture.Generic.Get("/ttd/basic/api/v1/profile/user", token);
        using var profile = await profileResponse.Read<UserProfile>();
        Assert.Equal(HttpStatusCode.OK, profile.Response.StatusCode);

        DataElement model = instance.Data.Model!.Data.Single(d => d.DataType == "model");
        using var formDataResponse = await fixture.Generic.Get(
            $"/ttd/basic/instances/{instance.Data.Model.Id}/data/{model.Id}",
            token
        );
        using var formData = await formDataResponse.Read<JsonElement>();
        Assert.Equal(HttpStatusCode.OK, formData.Response.StatusCode);

        Assert.NotNull(profile.Data.Model!.Party?.Name);
        Assert.NotNull(profile.Data.Model.Email);
        Assert.NotNull(profile.Data.Model.PhoneNumber);
        Assert.Equal(profile.Data.Model.Party.Name, formData.Data.Model.GetProperty("property1").GetString());
        Assert.Equal(profile.Data.Model.Email, formData.Data.Model.GetProperty("property2").GetString());
        Assert.Equal(profile.Data.Model.PhoneNumber, formData.Data.Model.GetProperty("property3").GetString());
    }
}
