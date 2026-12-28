using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Encodings.Web;
using Altinn.App.Api.Infrastructure.Authentication;
using Altinn.App.Core.Constants;
using Altinn.App.Tests.Common.Auth;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using Moq;

namespace Altinn.App.Api.Tests.Infrastructure.Authentication;

public class RuntimeAuthenticationHandlerTests
{
    private const string CookieName = General.RuntimeCookieName;
    private const int UserId = 1337;

    private readonly Mock<IConfigurationManager<OpenIdConnectConfiguration>> _configuration = new();

    public RuntimeAuthenticationHandlerTests()
    {
        var configuration = new OpenIdConnectConfiguration { Issuer = "https://platform.example/authentication" };
        configuration.SigningKeys.Add(JwtTokenMock.GetPublicKey());
        _configuration.Setup(c => c.GetConfigurationAsync(It.IsAny<CancellationToken>())).ReturnsAsync(configuration);
    }

    private static string UserToken() => TestAuthentication.GetUserToken(userId: UserId);

    private async Task<AuthenticateResult> Authenticate(
        Action<HttpRequest> request,
        IConfigurationManager<OpenIdConnectConfiguration>? configuration = null,
        bool withConfiguration = true
    )
    {
        var options = new RuntimeAuthenticationOptions
        {
            CookieName = CookieName,
            ConfigurationManager = withConfiguration ? configuration ?? _configuration.Object : null,
            TokenValidationParameters = new TokenValidationParameters
            {
                ValidateIssuerSigningKey = true,
                ValidateIssuer = false,
                ValidateAudience = false,
                RequireExpirationTime = true,
                ValidateLifetime = true,
                ClockSkew = TimeSpan.Zero,
            },
        };
        var monitor = new Mock<IOptionsMonitor<RuntimeAuthenticationOptions>>();
        monitor.Setup(m => m.Get(It.IsAny<string>())).Returns(options);

        var handler = new RuntimeAuthenticationHandler(monitor.Object, NullLoggerFactory.Instance, UrlEncoder.Default);
        var context = new DefaultHttpContext();
        request(context.Request);
        var scheme = new AuthenticationScheme(
            RuntimeAuthenticationDefaults.AuthenticationScheme,
            null,
            typeof(RuntimeAuthenticationHandler)
        );
        await handler.InitializeAsync(scheme, context);
        return await handler.AuthenticateAsync();
    }

    private static void AssertUser(AuthenticateResult result)
    {
        Assert.True(result.Succeeded, result.Failure?.Message);
        Assert.Equal("JwtCookie", result.Ticket!.AuthenticationScheme);
        Assert.Equal(UserId.ToString(), result.Principal!.FindFirstValue(AltinnClaimTypes.UserId));
        Assert.True(result.Principal.Identity!.IsAuthenticated);
    }

    [Fact]
    public async Task NoToken_ReturnsNoResult()
    {
        var result = await Authenticate(_ => { });

        Assert.True(result.None);
    }

    [Fact]
    public async Task BearerToken_Authenticates()
    {
        var result = await Authenticate(request => request.Headers.Authorization = $"Bearer {UserToken()}");

        AssertUser(result);
    }

    [Fact]
    public async Task RuntimeCookie_Authenticates()
    {
        var result = await Authenticate(request => request.Headers.Cookie = $"{CookieName}={UserToken()}");

        AssertUser(result);
    }

    [Fact]
    public async Task AltinnTokenCookie_ReturnsNoResult()
    {
        var result = await Authenticate(request => request.Headers.Cookie = $".ALTINNTOKEN={UserToken()}");

        Assert.True(result.None);
    }

    [Fact]
    public async Task RuntimeCookieInChunks_Authenticates()
    {
        string token = UserToken();
        int half = token.Length / 2;
        var result = await Authenticate(request =>
            request.Headers.Cookie =
                $"{CookieName}=chunks-2; {CookieName}C1={token[..half]}; {CookieName}C2={token[half..]}"
        );

        AssertUser(result);
    }

    [Fact]
    public async Task BearerToken_ComesBeforeTheCookies()
    {
        var result = await Authenticate(request =>
        {
            request.Headers.Authorization = "Bearer not-a-jwt";
            request.Headers.Cookie = $"{CookieName}={UserToken()}";
        });

        Assert.False(result.Succeeded);
        Assert.NotNull(result.Failure);
    }

    [Fact]
    public async Task OtherAuthorizationScheme_FallsBackToTheCookie()
    {
        var result = await Authenticate(request =>
        {
            request.Headers.Authorization = "Basic dXNlcjpwYXNz";
            request.Headers.Cookie = $"{CookieName}={UserToken()}";
        });

        AssertUser(result);
    }

    [Fact]
    public async Task OtherCookie_ReturnsNoResult()
    {
        var result = await Authenticate(request => request.Headers.Cookie = $"OtherCookie={UserToken()}");

        Assert.True(result.None);
    }

    [Fact]
    public async Task NotAJwt_Fails()
    {
        var result = await Authenticate(request => request.Headers.Authorization = "Bearer not-a-jwt");

        Assert.False(result.Succeeded);
        Assert.False(result.None);
        Assert.DoesNotContain("not-a-jwt", result.Failure!.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExpiredToken_Fails()
    {
        string token = JwtTokenMock.GenerateToken(
            TestAuthentication.GetUserPrincipal(UserId),
            TimeSpan.FromMinutes(5),
            new FixedTimeProvider(DateTimeOffset.UtcNow.AddHours(-1))
        );

        var result = await Authenticate(request => request.Headers.Authorization = $"Bearer {token}");

        Assert.False(result.Succeeded);
        Assert.IsType<SecurityTokenExpiredException>(result.Failure);
    }

    [Fact]
    public async Task TokenSignedWithAnotherKey_FailsAndRefreshesTheConfiguration()
    {
        using var rsa = RSA.Create(2048);
        var handler = new JwtSecurityTokenHandler();
        string token = handler.WriteToken(
            handler.CreateToken(
                new SecurityTokenDescriptor
                {
                    Subject = new ClaimsIdentity([new Claim(AltinnClaimTypes.UserId, UserId.ToString())]),
                    Expires = DateTime.UtcNow.AddMinutes(5),
                    SigningCredentials = new SigningCredentials(
                        new RsaSecurityKey(rsa) { KeyId = "other" },
                        SecurityAlgorithms.RsaSha256
                    ),
                }
            )
        );

        var result = await Authenticate(request => request.Headers.Authorization = $"Bearer {token}");

        Assert.False(result.Succeeded);
        Assert.IsAssignableFrom<SecurityTokenSignatureKeyNotFoundException>(result.Failure);
        _configuration.Verify(c => c.RequestRefresh(), Times.Once);
    }

    [Fact]
    public async Task WithoutTheOpenIdConfiguration_NoTokenIsValid()
    {
        var result = await Authenticate(
            request => request.Headers.Authorization = $"Bearer {UserToken()}",
            withConfiguration: false
        );

        Assert.False(result.Succeeded);
        Assert.False(result.None);
    }

    [Fact]
    public async Task ShortClaimTypes_AreMappedAsJwtSecurityTokenHandlerMapsThem()
    {
        var payload = new JwtPayload { ["sub"] = "subject", [AltinnClaimTypes.UserId] = UserId.ToString() };
        string token = JwtTokenMock.GenerateToken(payload, TimeSpan.FromMinutes(5));

        var result = await Authenticate(request => request.Headers.Authorization = $"Bearer {token}");

        Assert.True(result.Succeeded, result.Failure?.Message);
        Assert.Equal("subject", result.Principal!.FindFirstValue(ClaimTypes.NameIdentifier));
    }

    [Fact]
    public async Task FailingToGetTheOpenIdConfiguration_Throws()
    {
        var configuration = new Mock<IConfigurationManager<OpenIdConnectConfiguration>>();
        configuration
            .Setup(c => c.GetConfigurationAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("unreachable"));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Authenticate(request => request.Headers.Authorization = $"Bearer {UserToken()}", configuration.Object)
        );
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
