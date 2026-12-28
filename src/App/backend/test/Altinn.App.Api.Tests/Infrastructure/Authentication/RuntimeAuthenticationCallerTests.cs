using System.Net.Http.Headers;
using System.Net.Http.Json;
using Altinn.App.Core.Constants;
using Altinn.App.Core.Features;
using Altinn.App.Core.Features.Auth;
using Altinn.App.Core.Internal.Auth;
using Altinn.App.Tests.Common.Auth;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;

namespace Altinn.App.Api.Tests.Infrastructure.Authentication;

/// <summary>
/// The principal, <see cref="IAuthenticationContext.Current"/> and the token forwarded to the platform name the same
/// caller, whatever tokens the request carries.
/// </summary>
public class RuntimeAuthenticationCallerTests(ITestOutputHelper outputHelper) : ApiTestBase(outputHelper)
{
    private const string Org = "tdd";
    private const string App = "contributer-restriction";
    private const string ProbePath = "/caller-probe";
    private const string CookieName = General.RuntimeCookieName;

    private sealed record Caller(
        bool IsAuthenticated,
        string? PrincipalUserId,
        int? CurrentUserId,
        string CurrentToken,
        string UserToken,
        string ResolvedToken
    );

    [Fact]
    public async Task BearerAndCookieOfDifferentUsers_AllNameTheBearersUser()
    {
        string bearer = TestAuthentication.GetUserToken(userId: 1001, partyId: 501001);
        string cookie = TestAuthentication.GetUserToken(userId: 1002, partyId: 501002);

        Caller caller = await Probe(request =>
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
            request.Headers.Add("Cookie", $"{CookieName}={cookie}");
        });

        AssertCaller(caller, 1001, bearer);
    }

    [Fact]
    public async Task CookieOnly_AllNameTheCookiesUser()
    {
        string cookie = TestAuthentication.GetUserToken(userId: 1002, partyId: 501002);

        Caller caller = await Probe(request => request.Headers.Add("Cookie", $"{CookieName}={cookie}"));

        AssertCaller(caller, 1002, cookie);
    }

    [Fact]
    public async Task CookieInChunks_AllNameTheCookiesUser()
    {
        string cookie = TestAuthentication.GetUserToken(userId: 1002, partyId: 501002);
        int half = cookie.Length / 2;

        Caller caller = await Probe(request =>
            request.Headers.Add(
                "Cookie",
                $"{CookieName}=chunks-2; {CookieName}C1={cookie[..half]}; {CookieName}C2={cookie[half..]}"
            )
        );

        AssertCaller(caller, 1002, cookie);
    }

    [Fact]
    public async Task AltinnTokenCookie_IsNotRead()
    {
        string cookie = TestAuthentication.GetUserToken(userId: 1002, partyId: 501002);

        Caller caller = await Probe(request => request.Headers.Add("Cookie", $".ALTINNTOKEN={cookie}"));

        AssertNoCaller(caller);
    }

    [Fact]
    public async Task NoToken_NoCaller()
    {
        Caller caller = await Probe(_ => { });

        AssertNoCaller(caller);
    }

    [Fact]
    public async Task InvalidBearerAndValidCookie_NoCaller()
    {
        string cookie = TestAuthentication.GetUserToken(userId: 1002, partyId: 501002);

        Caller caller = await Probe(request =>
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "not-a-jwt");
            request.Headers.Add("Cookie", $"{CookieName}={cookie}");
        });

        AssertNoCaller(caller);
    }

    private static void AssertCaller(Caller caller, int userId, string token)
    {
        Assert.True(caller.IsAuthenticated);
        Assert.Equal(userId.ToString(), caller.PrincipalUserId);
        Assert.Equal(userId, caller.CurrentUserId);
        Assert.Equal(token, caller.CurrentToken);
        Assert.Equal(token, caller.UserToken);
        Assert.Equal(token, caller.ResolvedToken);
    }

    private static void AssertNoCaller(Caller caller)
    {
        Assert.False(caller.IsAuthenticated);
        Assert.Null(caller.PrincipalUserId);
        Assert.Null(caller.CurrentUserId);
        Assert.Equal("", caller.CurrentToken);
        Assert.Equal("", caller.UserToken);
        Assert.Equal("", caller.ResolvedToken);
    }

    private async Task<Caller> Probe(Action<HttpRequestMessage> request)
    {
        OverrideServicesForThisTest = services => services.AddSingleton<IStartupFilter, ProbeStartupFilter>();
        using HttpClient client = GetRootedClient(Org, App);
        using var message = new HttpRequestMessage(HttpMethod.Get, ProbePath);
        request(message);

        using HttpResponseMessage response = await client.SendAsync(message);
        string body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {body}");
        return (await response.Content.ReadFromJsonAsync<Caller>(JsonSerializerOptions))!;
    }

    // Answers the probe path at the end of the app's pipeline, after the app's authentication has run.
    private sealed class ProbeStartupFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) =>
            app =>
            {
                next(app);
                app.Run(async context =>
                {
                    if (context.Request.Path != ProbePath)
                    {
                        context.Response.StatusCode = StatusCodes.Status404NotFound;
                        return;
                    }

                    IServiceProvider services = context.RequestServices;
                    Authenticated current = services.GetRequiredService<IAuthenticationContext>().Current;
                    string resolved =
                        current is Authenticated.User
                            ? await services
                                .GetRequiredService<IAuthenticationTokenResolver>()
                                .GetAccessToken(AuthenticationMethod.CurrentUser())
                            : "";
                    await context.Response.WriteAsJsonAsync(
                        new Caller(
                            context.User.Identity?.IsAuthenticated ?? false,
                            context.User.FindFirst(AltinnClaimTypes.UserId)?.Value,
                            (current as Authenticated.User)?.UserId,
                            current.Token,
                            services.GetRequiredService<IUserTokenProvider>().GetUserToken(),
                            resolved
                        ),
                        JsonSerializerOptions
                    );
                });
            };
    }
}
