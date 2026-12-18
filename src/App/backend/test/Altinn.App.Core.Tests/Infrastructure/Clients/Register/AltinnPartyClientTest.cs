using System.Net;
using System.Net.Http.Json;
using Altinn.App.Core.Configuration;
using Altinn.App.Core.Constants;
using Altinn.App.Core.Features;
using Altinn.App.Core.Helpers;
using Altinn.App.Core.Infrastructure.Clients.Register;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Internal.Auth;
using Altinn.App.Core.Models;
using Altinn.Common.AccessTokenClient.Services;
using Altinn.Platform.Register.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using Moq.Protected;

namespace Altinn.App.Core.Tests.Infrastructure.Clients.Register;

public class AltinnPartyClientTest
{
    private const string UserToken =
        "eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9.eyJzdWIiOiIxMjM0NTY3ODkwIiwibmFtZSI6IkpvaG4gRG9lIiwiaWF0IjoxNTE2MjM5MDIyfQ.SflKxwRJSMeKKF2QT4fwpMeJf36POk6yJV_adQssw5c";
    private const string PlatformAccessToken = "platform-access-token";
    private const string SubscriptionKey = "subscription-key";
    private const string ApiRegisterEndpoint = "https://localhost/api/v1/";
    private const string NationalIdentityNumber = "01017512345";

    [Fact]
    public async Task GetParty_OK_CallsCorrectUrl_SetsCorrectHeaders()
    {
        // Arrange
        HttpRequestMessage? capturedRequest = null;
        const int partyId = 123;
        var fixture = Fixture.Create(requestCallback: req => capturedRequest = req);

        // Act
        var result = await fixture.Client.GetParty(partyId);

        // Assert
        Assert.NotNull(result);
        Assert.Equal(partyId, result.PartyId);

        Assert.NotNull(capturedRequest);
        Assert.Equal(HttpMethod.Get, capturedRequest.Method);
        Assert.Equal(SubscriptionKey, capturedRequest.GetHeader(General.SubscriptionKeyHeaderName));
        Assert.Equal(PlatformAccessToken, capturedRequest.GetHeader(General.PlatformAccessTokenHeaderName));
        Assert.Equal($"Bearer {UserToken}", capturedRequest.GetHeader("Authorization"));
        Assert.Equal($"{ApiRegisterEndpoint}parties/123", capturedRequest.RequestUri!.ToString());
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)] // user token: no such party, or not one the user can represent
    [InlineData(HttpStatusCode.NotFound)] // service owner token: no such party
    [InlineData(HttpStatusCode.BadRequest)] // an id that can't be a party
    public async Task GetParty_NoSuchParty_LogsWarningAndReturnsNull(HttpStatusCode statusCode)
    {
        // Arrange
        var fixture = Fixture.Create();
        fixture
            .HttpMessageHandlerMock.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>()
            )
            .ReturnsAsync(new HttpResponseMessage(statusCode));

        // Act
        var result = await fixture.Client.GetParty(123);

        // Assert
        Assert.Null(result);
        fixture.LoggerMock.VerifyCall(LogLevel.Warning, "has no party", Times.Once());
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task GetParty_UnexpectedStatus_Throws(HttpStatusCode statusCode)
    {
        // Arrange
        var fixture = Fixture.Create();
        fixture
            .HttpMessageHandlerMock.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>()
            )
            .ReturnsAsync(new HttpResponseMessage(statusCode));

        // Act
        var act = async () => await fixture.Client.GetParty(123);

        // Assert
        await Assert.ThrowsAsync<PlatformHttpException>(act);
    }

    [Fact]
    public async Task LookupParty_CallsCorrectUrl_SetsCorrectHeaders()
    {
        // Arrange
        HttpRequestMessage? capturedRequest = null;
        const string orgNumber = "123456789";
        var fixture = Fixture.Create(requestCallback: req => capturedRequest = req);

        // Act
        var result = await fixture.Client.LookupParty(new PartyLookup { OrgNo = orgNumber });

        // Assert
        Assert.NotNull(result);
        Assert.Equal(orgNumber, result.OrgNumber);

        Assert.NotNull(capturedRequest);
        Assert.Equal(HttpMethod.Post, capturedRequest.Method);
        Assert.Equal(SubscriptionKey, capturedRequest.GetHeader(General.SubscriptionKeyHeaderName));
        Assert.Equal(PlatformAccessToken, capturedRequest.GetHeader(General.PlatformAccessTokenHeaderName));
        Assert.Equal($"Bearer {UserToken}", capturedRequest.GetHeader("Authorization"));
        Assert.Equal($"{ApiRegisterEndpoint}parties/lookup", capturedRequest.RequestUri!.ToString());
    }

    [Fact]
    public async Task LookupParty_AnyError_LogsEventAndThrowsException()
    {
        // Arrange
        var fixture = Fixture.Create();
        fixture.RespondWith(HttpStatusCode.BadRequest, NationalIdentityNumber);

        // Act
        var act = async () => await fixture.Client.LookupParty(new PartyLookup { Ssn = NationalIdentityNumber });

        // Assert
        await Assert.ThrowsAsync<PlatformHttpException>(act);
        fixture.LoggerMock.VerifyCall(
            LogLevel.Error,
            "Looking up a party by national identity number failed with status code BadRequest",
            Times.Once()
        );
        fixture.LoggerMock.VerifyCall(LogLevel.Error, NationalIdentityNumber, Times.Never());
    }

    [Fact]
    public async Task GetPartyIdByUrn_Error_Logs_The_Urns_Type_Without_Its_Value()
    {
        // Arrange
        var fixture = Fixture.Create();
        fixture.RespondWith(HttpStatusCode.BadRequest, NationalIdentityNumber);

        // Act
        var act = async () =>
            await fixture.Client.GetPartyIdByUrn($"urn:altinn:person:identifier-no:{NationalIdentityNumber}");

        // Assert
        await Assert.ThrowsAsync<PlatformHttpException>(act);
        fixture.LoggerMock.VerifyCall(
            LogLevel.Error,
            "a URN of type urn:altinn:person:identifier-no failed",
            Times.Once()
        );
        fixture.LoggerMock.VerifyCall(LogLevel.Error, NationalIdentityNumber, Times.Never());
    }

    private sealed record Fixture(
        AltinnPartyClient Client,
        Mock<HttpMessageHandler> HttpMessageHandlerMock,
        Mock<ILogger<AltinnPartyClient>> LoggerMock
    )
    {
        /// <summary>Answers every request with <paramref name="statusCode"/> and a body that repeats <paramref name="body"/>.</summary>
        public void RespondWith(HttpStatusCode statusCode, string body) =>
            HttpMessageHandlerMock
                .Protected()
                .Setup<Task<HttpResponseMessage>>(
                    "SendAsync",
                    ItExpr.IsAny<HttpRequestMessage>(),
                    ItExpr.IsAny<CancellationToken>()
                )
                .ReturnsAsync(() => new HttpResponseMessage(statusCode) { Content = new StringContent(body) });

        public static Fixture Create(
            string userToken = UserToken,
            string platformAccessToken = PlatformAccessToken,
            string subscriptionKey = SubscriptionKey,
            string apiRegisterEndpoint = ApiRegisterEndpoint,
            Action<HttpRequestMessage>? requestCallback = null
        )
        {
            var loggerMock = new Mock<ILogger<AltinnPartyClient>>();

            var appMetadataMock = new Mock<IAppMetadata>();
            appMetadataMock.Setup(m => m.ApplicationMetadata).Returns(new ApplicationMetadata("org/app"));

            // Valid JWT format required by JwtToken.Parse
            const string validJwtToken =
                "eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9.eyJzdWIiOiIxMjM0NTY3ODkwIiwibmFtZSI6IkpvaG4gRG9lIiwiaWF0IjoxNTE2MjM5MDIyfQ.SflKxwRJSMeKKF2QT4fwpMeJf36POk6yJV_adQssw5c";
            var authenticationTokenResolverMock = new Mock<IAuthenticationTokenResolver>();
            authenticationTokenResolverMock
                .Setup(m => m.GetAccessToken(It.IsAny<AuthenticationMethod>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(JwtToken.Parse(validJwtToken));

            var accessTokenGeneratorMock = new Mock<IAccessTokenGenerator>();
            accessTokenGeneratorMock
                .Setup(m => m.GenerateAccessToken(It.IsAny<string>(), It.IsAny<string>()))
                .Returns(platformAccessToken);

            var httpMessageHandlerMock = new Mock<HttpMessageHandler>();
            httpMessageHandlerMock
                .Protected()
                .Setup<Task<HttpResponseMessage>>(
                    "SendAsync",
                    ItExpr.IsAny<HttpRequestMessage>(),
                    ItExpr.IsAny<CancellationToken>()
                )
                .Callback<HttpRequestMessage, CancellationToken>(
                    (req, cancellationToken) => requestCallback?.Invoke(req)
                )
                .ReturnsAsync(
                    (HttpRequestMessage request, CancellationToken cancellationToken) =>
                    {
                        return request.Method.Method switch
                        {
                            "GET" => new HttpResponseMessage(HttpStatusCode.OK)
                            {
                                Content = new StringContent($"{{\"partyId\": {request.RequestUri!.Segments.Last()} }}"),
                            },
                            "POST" => new HttpResponseMessage(HttpStatusCode.OK)
                            {
                                Content = new StringContent(
                                    $"{{\"orgNumber\": \"{request.Content!.ReadFromJsonAsync<PartyLookup>(CancellationToken.None).Result!.OrgNo}\" }}"
                                ),
                            },
                            _ => throw new InvalidOperationException("Unexpected HTTP method"),
                        };
                    }
                );

            var services = new ServiceCollection();
            services.AddSingleton(loggerMock.Object);
            services.AddSingleton(appMetadataMock.Object);
            services.AddSingleton(authenticationTokenResolverMock.Object);
            services.AddSingleton(accessTokenGeneratorMock.Object);
            services.AddSingleton<IOptionsMonitor<PlatformSettings>>(
                new TestOptionsMonitor<PlatformSettings>(
                    TestRuntimeConfiguration.Fill(
                        new PlatformSettings
                        {
                            ApiRegisterEndpoint = apiRegisterEndpoint,
                            SubscriptionKey = subscriptionKey,
                        }
                    )
                )
            );
            var serviceProvider = services.BuildServiceProvider();

            var altinnPartyClient = new AltinnPartyClient(
                new HttpClient(httpMessageHandlerMock.Object),
                serviceProvider
            );

            return new Fixture(altinnPartyClient, httpMessageHandlerMock, loggerMock);
        }
    }
}

internal static class AltinnPartyClientTestExtensions
{
    public static string GetHeader(this HttpRequestMessage request, string headerName)
    {
        return request.Headers.Contains(headerName)
            ? request.Headers.GetValues(headerName).First()
            : throw new InvalidOperationException($"Header '{headerName}' not found in request.");
    }

    public static void VerifyCall<T>(
        this Mock<ILogger<T>> loggerMock,
        LogLevel logLevel,
        string? partialMessage = null,
        Times? times = null
    )
    {
        loggerMock.Verify(
            logger =>
                logger.Log(
                    logLevel,
                    It.IsAny<EventId>(),
                    It.Is<It.IsAnyType>(
                        (value, _) =>
                            partialMessage == null || (value != null && value.ToString()!.Contains(partialMessage))
                    ),
                    It.IsAny<Exception>(),
                    It.IsAny<Func<It.IsAnyType, Exception?, string>>()
                ),
            times ?? Times.Once()
        );
    }
}
