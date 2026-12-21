using Altinn.App.Core.Internal.Language;
using Altinn.Platform.Profile.Models;

namespace Altinn.App.Core.Tests.Features.Auth;

public class AuthenticationInfoTests
{
    [Fact]
    public async Task Test_User_Get_Language_From_Profile()
    {
        var user = TestAuthentication.GetUserAuthentication(
            profileSettingPreference: new ProfileSettingPreference { Language = LanguageConst.En }
        );

        var lang = await user.GetLanguage();

        Assert.Equal(LanguageConst.En, lang);
    }

    [Fact]
    public async Task Test_User_Get_Default_Language()
    {
        var user = TestAuthentication.GetUserAuthentication();

        var lang = await user.GetLanguage();

        Assert.Equal(LanguageConst.Nb, lang);
    }

    [Fact]
    public async Task Test_Unauth_Get_Default_Language()
    {
        var user = TestAuthentication.GetNoneAuthentication();

        var lang = await user.GetLanguage();

        Assert.Equal(LanguageConst.Nb, lang);
    }
}
