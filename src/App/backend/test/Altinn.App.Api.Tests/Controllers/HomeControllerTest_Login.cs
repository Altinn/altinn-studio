using System.Net;
using Altinn.App.Core.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;

namespace Altinn.App.Api.Tests.Controllers;

public class HomeControllerTestLogin : ApiTestBase
{
    private const string Org = "tdd";
    private const string App = "contributer-restriction";

    public HomeControllerTestLogin(ITestOutputHelper outputHelper)
        : base(outputHelper) { }

    [Fact]
    public async Task Index_Unauthenticated_Redirects_To_The_Configured_Login_Page()
    {
        // The endpoint the app calls itself can point inside the runtime cluster, so the browser must never go there.
        OverrideServicesForThisTest = services =>
            services.Configure<PlatformFrontendSettings>(settings =>
                settings.LoginUrl = "https://platform.example.no/authentication/api/v1/authentication?goto={goTo}"
            );
        OverrideServicesForAllTests = services =>
            services.Configure<PlatformSettings>(settings =>
                settings.ApiAuthenticationEndpoint = "http://platform-proxy.internal/authentication/api/v1/"
            );
        using var client = GetRootedClient(Org, App);

        var response = await client.GetAsync($"{Org}/{App}/?dontChooseReportee=true");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal(
            "https://platform.example.no/authentication/api/v1/authentication?goto="
                + Uri.EscapeDataString($"https://localhost/{Org}/{App}")
                + "&DontChooseReportee=true",
            response.Headers.Location?.ToString()
        );
    }
}
