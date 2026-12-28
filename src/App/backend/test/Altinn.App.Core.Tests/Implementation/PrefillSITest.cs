using Altinn.App.Core.Features;
using Altinn.App.Core.Features.Auth;
using Altinn.App.Core.Implementation;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Internal.Registers;
using Altinn.App.Core.Internal.WorkflowEngine.Models.AppCommand;
using Altinn.App.Tests.Common.Auth;
using Altinn.Platform.Profile.Models;
using Altinn.Platform.Register.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;

namespace Altinn.App.Core.Tests;

public class PrefillTestDataModel
{
    public TestPrefillFields? Prefill { get; set; }
}

public class TestPrefillFields
{
    public string? EraSourceEnvironment { get; set; }
    public string? KanOppretteAarligMelding { get; set; }
    public string? ArkivSaksId { get; set; }
    public string? InnsendingSvarfrist { get; set; }
    public string? YrkesskadeforsikringPolisenummer { get; set; }
    public string? YrkesskadeforsikringNavn { get; set; }
    public string? YrkesskadeforsikringGyldigTilDato { get; set; }
}

public class PrefillContactPersonModel
{
    public ContactPerson? Kontaktperson { get; set; }
}

public class ContactPerson
{
    public string? Navn { get; set; }
    public string? Epost { get; set; }
    public string? Telefonnummer { get; set; }
}

public class PrefillSITests
{
    private const int PartyId = 500600;

    private const string UserProfilePrefill = """
        {
          "UserProfile": {
            "Party.Name": "Kontaktperson.Navn",
            "Email": "Kontaktperson.Epost",
            "PhoneNumber": "Kontaktperson.Telefonnummer"
          }
        }
        """;

    private static readonly UserProfile _profile = new()
    {
        UserId = 1337,
        Email = "ola@example.com",
        PhoneNumber = "99999999",
        Party = new Party { PartyId = 1001, Name = "Ola Nordmann" },
    };

    private static Authenticated.App AppCallbackFor(Actor actor) =>
        TestAuthentication.GetAppAuthentication(
            actor,
            getUserProfile: userId => Task.FromResult(userId == _profile.UserId ? _profile : null)
        );

    private static async Task<PrefillContactPersonModel> PrefillFromUserProfile(Authenticated current)
    {
        var appResources = new Mock<IAppResources>();
        appResources.Setup(r => r.GetPrefillJson("model")).Returns(UserProfilePrefill);
        var registerClient = new Mock<IRegisterClient>();
        registerClient
            .Setup(r => r.GetPartyUnchecked(PartyId, It.IsAny<StorageAuthenticationMethod?>(), default))
            .ReturnsAsync(new Party { PartyId = PartyId });
        var services = new ServiceCollection();
        services.AddSingleton(registerClient.Object);
        await using var sp = services.BuildStrictServiceProvider();
        var prefill = new PrefillSI(
            Mock.Of<ILogger<PrefillSI>>(),
            appResources.Object,
            Mock.Of<IAuthenticationContext>(a => a.Current == current),
            sp
        );

        var dataModel = new PrefillContactPersonModel();
        await prefill.PrefillDataModel(
            PartyId.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "model",
            dataModel
        );
        return dataModel;
    }

    [Fact]
    public async Task PrefillDataModel_InACallbackForAUser_FillsFromTheUsersProfile()
    {
        var dataModel = await PrefillFromUserProfile(
            AppCallbackFor(new Actor { UserId = 1337, AuthenticationLevel = 2 })
        );

        Assert.Equal("Ola Nordmann", dataModel.Kontaktperson?.Navn);
        Assert.Equal("ola@example.com", dataModel.Kontaktperson?.Epost);
        Assert.Equal("99999999", dataModel.Kontaktperson?.Telefonnummer);
    }

    [Fact]
    public async Task PrefillDataModel_InACallbackForAServiceOwner_LeavesTheProfileFieldsEmpty()
    {
        var dataModel = await PrefillFromUserProfile(
            AppCallbackFor(new Actor { OrgId = "ttd", AuthenticationLevel = 3 })
        );

        Assert.Null(dataModel.Kontaktperson);
    }

    [Fact]
    public async Task PrefillDataModel_AssignsValuesCorrectly()
    {
        var externalPrefill = new Dictionary<string, string>
        {
            { "Prefill.EraSourceEnvironment", "prod" },
            { "Prefill.KanOppretteAarligMelding", "True" },
            { "Prefill.ArkivSaksId", "1203228" },
            { "Prefill.InnsendingSvarfrist", "2025-01-01T00:00:00.0000000" },
            { "Prefill.YrkesskadeforsikringPolisenummer", "301738.1" },
            { "Prefill.YrkesskadeforsikringNavn", "S'oderberg og Partners" },
            { "Prefill.YrkesskadeforsikringGyldigTilDato", "2023-12-31T12:00:00.000+01:00" },
        };

        var dataModel = new PrefillTestDataModel();

        var loggerMock = new Mock<ILogger<PrefillSI>>();
        var appResourcesMock = new Mock<IAppResources>();
        var authenticationContextMock = new Mock<IAuthenticationContext>();
        var services = new ServiceCollection();
        var registryClientMock = new Mock<IRegisterClient>();
        services.AddSingleton<IRegisterClient>(registryClientMock.Object);
        await using var sp = services.BuildStrictServiceProvider();

        var prefillToTest = new PrefillSI(
            loggerMock.Object,
            appResourcesMock.Object,
            authenticationContextMock.Object,
            sp
        );

        prefillToTest.PrefillDataModel(dataModel, externalPrefill, continueOnError: false);

        Assert.NotNull(dataModel.Prefill);
        Assert.Equal("prod", dataModel.Prefill.EraSourceEnvironment);
        Assert.Equal("True", dataModel.Prefill.KanOppretteAarligMelding);
        Assert.Equal("1203228", dataModel.Prefill.ArkivSaksId);
        Assert.Equal("2025-01-01T00:00:00.0000000", dataModel.Prefill.InnsendingSvarfrist);
        Assert.Equal("301738.1", dataModel.Prefill.YrkesskadeforsikringPolisenummer);
        Assert.Equal("S'oderberg og Partners", dataModel.Prefill.YrkesskadeforsikringNavn);
        Assert.Equal("2023-12-31T12:00:00.000+01:00", dataModel.Prefill.YrkesskadeforsikringGyldigTilDato);
    }
}
