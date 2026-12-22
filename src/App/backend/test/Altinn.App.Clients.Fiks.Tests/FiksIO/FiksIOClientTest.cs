using System.Text.Json;
using Altinn.App.Clients.Fiks.Exceptions;
using Altinn.App.Clients.Fiks.Extensions;
using Altinn.App.Clients.Fiks.FiksIO;
using Altinn.App.Clients.Fiks.FiksIO.Models;
using KS.Fiks.IO.Client.Amqp;
using KS.Fiks.IO.Client.Models;
using KS.Fiks.IO.Client.Send;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Moq;
using RabbitMQ.Client.Events;
using ExternalFiksIOConfiguration = KS.Fiks.IO.Client.Configuration.FiksIOConfiguration;

namespace Altinn.App.Clients.Fiks.Tests.FiksIO;

public class FiksIOClientTest
{
    private static readonly JsonSerializerOptions _jsonSerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    [Theory]
    [InlineData("Production")]
    [InlineData("AnythingElse")]
    public async Task InitialiseFiksIOClient_CallsCreateClientWithCorrectPayload_Default(string environment)
    {
        // Arrange
        var externalFiksIOClientMock = new Mock<KS.Fiks.IO.Client.IFiksIOClient>();
        ExternalFiksIOConfiguration? capturedConfig = null;
        await using var fixture = TestFixture.Create(services =>
        {
            services.AddFiksIOClient();
        });

        fixture.HostEnvironmentMock.Setup(x => x.EnvironmentName).Returns(environment);
        fixture
            .FiksIOClientFactoryMock.Setup(x =>
                x.CreateClient(It.IsAny<ExternalFiksIOConfiguration>(), It.IsAny<IAmqpWatcher>())
            )
            .ReturnsAsync(
                (ExternalFiksIOConfiguration config, IAmqpWatcher _) =>
                {
                    capturedConfig = config;
                    return externalFiksIOClientMock.Object;
                }
            )
            .Verifiable(Times.Once);

        // Act
        await fixture.FiksIOClient.Reconnect();

        // Assert
        Assert.Same(externalFiksIOClientMock.Object, fixture.FiksIOClient.GetUnderlyingFiksIOClient());
        Assert.NotNull(capturedConfig);
        fixture.FiksIOClientFactoryMock.Verify();

        await Verify(
                JsonSerializer.Serialize(FiksIOConfigurationExtract.Create(capturedConfig), _jsonSerializerOptions)
            )
            .UseDefaultSettings(environment);
    }

    [Theory]
    [InlineData(1, "https://custom-api.fiks.test", "amqp://custom-amqp.fiks.test")]
    [InlineData(2, "https://custom-api.fiks.test:443", "ignored://custom-amqp.fiks.test")]
    [InlineData(3, "https://custom-api.fiks.test", "amqp://custom-amqp.fiks.test:1234")]
    public async Task InitialiseFiksIOClient_CallsCreateClientWithCorrectPayload_Custom(
        int testId,
        string apiHost,
        string amqpHost
    )
    {
        // Arrange
        var fiksIOSettings = new FiksIOSettings
        {
            AccountId = Guid.Parse("2c83fc27-83da-4bc8-8d9c-d45e20d670f3"),
            IntegrationId = Guid.Parse("60646af0-187d-4533-87a8-50da7af8e8f1"),
            IntegrationPassword = "integration-passord",
            ApiHost = apiHost,
            AmqpHost = amqpHost,
            AccountPrivateKeyBase64 =
                "LS0tLS1CRUdJTiBQUklWQVRFIEtFWS0tLS0tCk1JSUV2UUlCQURBTkJna3Foa2lHOXcwQkFRRUZBQVNDQktjd2dnU2pBZ0VBQW9JQkFRQ29ybHdwS09QWmVRQWYKeXhXc1I5WUZFZVZaWGFVYUVNb29vdU9BM0VzSzVDUUpJWTBXak5EZ1pTR25VbVMydDFiNWVCTExENzRxbHN0UQo4cU1aVTlmUi9YMFpFM2ZwQXZFcXg0M0hPTXRna0M4UHhqc0JKVkpEM0FZM0h5WEs3UkkyT0hzenF5NWdMem1ZClIvVFN2Z2FNSm9zaVNoY2ZVaWthMkFMVXJ2ZzdlSTh0SkhFV3VyaXdQVE5PTXVhcjhkMHIrTTh3SnJDTlhBVUUKNW80aWFhNSt5aTRZdW5tbHRsSjZQTEtZekJUQnBtOE1Wcnd6ZEt2SnBlQ2RNaGYvaWNUS04vakJEOXNZMjJrUgppSVEyZXN1SUFQLzkyQk1wTDNIMzlTT3lRY3ZZUGJWek9ZK0ZONDB0VzFrSnNiZTRBMHlqbGRUdFdySThsS0VLCkJDaUY1U1RyQWdNQkFBRUNnZ0VBVVo1a2k2bjBiZ01sY3p6U0ZOV0JrbHh4YkVkcW51MG0xSGpVdWtKZHNUeG8KejE1RHBYaW5qUnlDSnpNdjlsVktLVlhYU2hnby9QU1FGbkFCU1QwUGZkVTVGY3djeGt1ZEpBVUE3amZsK0tocgpqU2R1MzRRT2hUVk9jSmVLc3VENVlmRDhkQ2pOUE04OUFCazVOa3VxWVdBNURITnJNc1dQakNTZllnZnpwdHBICnlTWS9JR1MrYlJSU2JjN2lDYlQ0ZU5OM2ViNmFHa0U4MXMydlltM1B0cnE0b1ZCRW9UOHNUdEFNRCthVE53SzUKUnI2OWtDL0VLSEdVTlI3N2YwZll1SUU3MGxFZHdPZnQ1YTNHZXVLSnI3U0xXUmJRTnN6NTRzdkMzTUtuMjBLMwp4RmYrbk9vcGd6WDJEOUxNeFphMk5hcGovY0Uzc3JxQnBNWnJRMis1S1FLQmdRRDNid01sSURvL1F2KzRiYm5QCkJwSmY5eVk1QnJybzVaYTZwNlFqcVh3OXp5ZVpQTlBMMnp5VHNFSlVPamlrSXdjWUFlVEZSQmpHOHJRdWZldUQKclJ2SmdiWld4MDlqOUptN3daWlV5dEtualJTdm5iSnVnWFFvU3lncUxNVE1oa3ZxcTJnOFhERDliWktVclFlVAp1aGY0L3FQZFJxVm13UkVaenEzZjUxQ01GUUtCZ1FDdWhWNkM2UGJ5R2h0OUt5TUhRTk1xRXJzd1dEWUI2eTlOCm0vay81eXRvRzdoQkhFQkZ3RTRudUlOd2hwekhndjFHS0JTbnllNG45TUp1aGFXUGEydXFKYzBpMEpTYXpyd1cKamN1VVRXWStydkowLzB1STg3eUtwOXJXc05ISU9TRyt0Z2Jqa2JWM09IeU9mRERBWkt6bWkwS3F2VXRrQ21zegptaTFVV2I0cy93S0JnSFAyd0ZlWENoVjZGaFZldjVXcWM5R3NLR3JUbjZmbGFrWWlxWWZaT0JSVDBUQTlWTm9XCjd3WWN0b2w1Ry9DNVJlclhnRnQvdGNrUUdLZ3RkY0twei9zWjR0WTY1UmRvbk9CbE0wcWNJQ3hNcjZRNjJWUjMKTVhScy9PNy9PbURNbENud21aS29kb0ZmNkRIc0FrQVhHSU1tL0srSkc1M1Q0R3JpOVpTWmVhT2RBb0dBTEZ5awppSnhWWVhjM2M1cktmYWFCeHRrYUVoRHFNWlNwNG8xNlR6OGc3b2JWVUYreENzbjJVK3g0Sk50aThPZ2dIM3hDCnU5LzlsTlNIcy9adS9rVHRDa1F2bitEclZXcWxyd24rTE1WNzd3VWpoby82a0daOGo3WlpUMmVFKytOaDY0dHoKdHRjc0RKRWtRRWZiVUp5R3d0ZTFhNWRRbWE1NFQ1YXFYUjJ1MU5zQ2dZRUFvSkorSlIyUjNOQmtIbFQ2NXN2MwpwSnNTN3BDQjRSNlNxS0p4SnF2TGdWdWNQSFlZZVlOb1ZwRWVXRTlNV1I5VHZCWnNrbUpVUERManBrN29aNXJGCnVKL2lSbGtHYWczTEhOa1VpQy9TWXFCNERkTlcyY2J4ekJCUmxOUGkzcGZTVHNGV2hNUHZ4S0VTaHhuRC9FV3EKek9jcWwzYmRRQmlTZW9aWEVsNDY1Rjg9Ci0tLS0tRU5EIFBSSVZBVEUgS0VZLS0tLS0=",
        };
        var externalFiksIOClientMock = new Mock<KS.Fiks.IO.Client.IFiksIOClient>();
        ExternalFiksIOConfiguration? capturedConfig = null;
        await using var fixture = TestFixture.Create(
            services =>
            {
                services.AddFiksIOClient().WithFiksIOConfig("CustomFiksIOSettings");
            },
            [("CustomFiksIOSettings", fiksIOSettings)]
        );

        fixture
            .FiksIOClientFactoryMock.Setup(x =>
                x.CreateClient(It.IsAny<ExternalFiksIOConfiguration>(), It.IsAny<IAmqpWatcher>())
            )
            .ReturnsAsync(
                (ExternalFiksIOConfiguration config, IAmqpWatcher _) =>
                {
                    capturedConfig = config;
                    return externalFiksIOClientMock.Object;
                }
            )
            .Verifiable(Times.Once);

        // Act
        await fixture.FiksIOClient.Reconnect();

        // Assert
        Assert.Same(externalFiksIOClientMock.Object, fixture.FiksIOClient.GetUnderlyingFiksIOClient());
        Assert.NotNull(capturedConfig);
        fixture.FiksIOClientFactoryMock.Verify();

        await Verify(
                JsonSerializer.Serialize(FiksIOConfigurationExtract.Create(capturedConfig), _jsonSerializerOptions)
            )
            .UseDefaultSettings(testId);
    }

    [Fact]
    public async Task Reconnect_DisposesAndSubscribesToEvents()
    {
        // Arrange
        var externalFiksIOClientMock = new Mock<KS.Fiks.IO.Client.IFiksIOClient>();
        var fixture = TestFixture.Create(services => // Don't dispose the fixture here, it messes with the verifications
        {
            services.AddFiksIOClient();
        });

        fixture
            .FiksIOClientFactoryMock.Setup(x =>
                x.CreateClient(It.IsAny<ExternalFiksIOConfiguration>(), It.IsAny<IAmqpWatcher>())
            )
            .ReturnsAsync(externalFiksIOClientMock.Object)
            .Verifiable(Times.Exactly(2));
        externalFiksIOClientMock.Setup(x => x.DisposeAsync()).Verifiable(Times.Once);
        externalFiksIOClientMock
            .Setup(x =>
                x.NewSubscriptionAsync(
                    It.IsAny<Func<MottattMeldingArgs, Task>>(),
                    It.IsAny<Func<ConsumerEventArgs, Task>>()
                )
            )
            .Returns(Task.CompletedTask)
            .Verifiable(Times.Exactly(2));

        // Act
        await fixture.FiksIOClient.OnMessageReceived(_ => Task.CompletedTask);
        await fixture.FiksIOClient.Reconnect();

        // Assert
        fixture.FiksIOClientFactoryMock.Verify();
        externalFiksIOClientMock.Verify();
    }

    [Fact]
    public async Task Reconnect_WhenCreatingTheReplacementFails_KeepsTheExistingClient()
    {
        // Arrange
        var existingClientMock = new Mock<KS.Fiks.IO.Client.IFiksIOClient>();
        var fixture = TestFixture.Create(services => // Don't dispose the fixture here, it messes with the verifications
        {
            services.AddFiksIOClient();
        });

        fixture
            .FiksIOClientFactoryMock.SetupSequence(x =>
                x.CreateClient(It.IsAny<ExternalFiksIOConfiguration>(), It.IsAny<IAmqpWatcher>())
            )
            .ReturnsAsync(existingClientMock.Object)
            .ThrowsAsync(new FiksIOException("Maskinporten token could not be retrieved"));

        // The client that is still in use must not be disposed on behalf of a replacement that was never built.
        existingClientMock.Setup(x => x.DisposeAsync()).Verifiable(Times.Never);
        existingClientMock.Setup(x => x.IsOpenAsync()).ReturnsAsync(true);

        await fixture.FiksIOClient.Reconnect();

        // Act
        await Assert.ThrowsAsync<FiksIOException>(() => fixture.FiksIOClient.Reconnect());

        // Assert
        Assert.Same(existingClientMock.Object, fixture.FiksIOClient.GetUnderlyingFiksIOClient());
        Assert.True(await fixture.FiksIOClient.IsHealthy());
        existingClientMock.Verify();
    }

    [Fact]
    public async Task Reconnect_WhenRetiringTheOldClientFails_KeepsTheReplacement()
    {
        // Arrange
        var existingClientMock = new Mock<KS.Fiks.IO.Client.IFiksIOClient>();
        var replacementClientMock = new Mock<KS.Fiks.IO.Client.IFiksIOClient>();
        var fixture = TestFixture.Create(services => // Don't dispose the fixture here, it messes with the verifications
        {
            services.AddFiksIOClient();
        });

        fixture
            .FiksIOClientFactoryMock.SetupSequence(x =>
                x.CreateClient(It.IsAny<ExternalFiksIOConfiguration>(), It.IsAny<IAmqpWatcher>())
            )
            .ReturnsAsync(existingClientMock.Object)
            .ReturnsAsync(replacementClientMock.Object);
        existingClientMock.Setup(x => x.DisposeAsync()).Throws(new FiksIOException("Connection already faulted"));

        await fixture.FiksIOClient.Reconnect();

        // Act
        await fixture.FiksIOClient.Reconnect();

        // Assert
        Assert.Same(replacementClientMock.Object, fixture.FiksIOClient.GetUnderlyingFiksIOClient());
    }

    private static FiksIOMessageRequest Request() =>
        new(Guid.NewGuid(), "test.message.type", Guid.NewGuid(), [], CorrelationId: "correlation-id-123");

    [Theory]
    [InlineData("Production", null, "https://api.fiks.ks.no")]
    [InlineData("Development", null, "https://api.fiks.test.ks.no")]
    [InlineData("Production", "https://custom-api.fiks.test:443", "https://custom-api.fiks.test")]
    public async Task FirstSend_UsesTheConfiguredCatalogAndSendApiWithoutAmqp(
        string environment,
        string? host,
        string authority
    )
    {
        var api = new RealFiksIO();
        await using var fixture = api.CreateFixture(services =>
            services.PostConfigure<FiksIOSettings>(settings => settings.ApiHost = host)
        );
        fixture.HostEnvironmentMock.Setup(x => x.EnvironmentName).Returns(environment);
        var request = Request() with
        {
            InReplyToMessage = Guid.NewGuid(),
            MessageLifetime = TimeSpan.FromDays(1),
            Payload = [new FiksIOMessagePayload("a.txt", "content"u8.ToArray())],
        };

        var result = await fixture.FiksIOClient.SendMessage(request);

        fixture.FiksIOClientFactoryMock.VerifyNoOtherCalls();
        Assert.Equal([authority, authority], api.Requests.Select(uri => uri.GetLeftPart(UriPartial.Authority)));
        Assert.Equal(TestHelpers.DefaultFiksIOSettings.AccountId, result.Sender);
        Assert.Equal(request.MessageType, result.MessageType);
        Assert.Equal(request.Recipient, result.Recipient);
        Assert.Equal(request.CorrelationId, result.CorrelationId);
        Assert.Equal(request.SendersReference, result.SendersReference);
        Assert.Equal(request.InReplyToMessage, result.InReplyToMessage);
        Assert.Equal(request.MessageLifetime, result.MessageLifetime);
        Assert.Equal(("a.txt", "content"), Assert.Single(await api.DecryptSentPackage()));
    }

    [Fact]
    public async Task Send_AfterDisposal_Throws()
    {
        await using var fixture = new RealFiksIO().CreateFixture();
        await fixture.FiksIOClient.DisposeAsync();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => fixture.FiksIOClient.SendMessage(Request()));
    }

    [Fact]
    public async Task Send_WhenRefused_MakesOneAttemptAndLeavesLoggingToTheCaller()
    {
        var api = new RealFiksIO { SendStatus = System.Net.HttpStatusCode.Unauthorized };
        var logger = new Mock<ILogger<FiksIOClient>>();
        await using var fixture = api.CreateFixture(services => services.AddSingleton(logger.Object));
        var request = Request();
        await Assert.ThrowsAsync<KS.Fiks.IO.Send.Client.Exceptions.FiksIOSendUnauthorizedException>(() =>
            fixture.FiksIOClient.SendMessage(request)
        );
        Assert.Single(api.Requests);
        logger.Verify(
            x =>
                x.Log(
                    It.IsIn(LogLevel.Warning, LogLevel.Error, LogLevel.Critical),
                    It.IsAny<EventId>(),
                    It.IsAny<It.IsAnyType>(),
                    It.IsAny<Exception>(),
                    It.IsAny<Func<It.IsAnyType, Exception?, string>>()
                ),
            Times.Never
        );
    }

    [Fact]
    public async Task Send_CancellationReachesTheHttpRequest()
    {
        using var cancellation = new CancellationTokenSource();
        var api = new RealFiksIO { OnPost = cancellation.Cancel };
        await using var fixture = api.CreateFixture();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            fixture.FiksIOClient.SendMessage(Request(), cancellation.Token)
        );
    }

    [Fact]
    public async Task Listener_ChildTaskCanReconnectAfterTheListenerReturns()
    {
        await using var fixture = TestFixture.Create(services => services.AddFiksIOClient());
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task? child = null;
        var deliver = await Subscribe(
            fixture,
            _ =>
            {
                child = Task.Run(async () =>
                {
                    await start.Task;
                    await fixture.FiksIOClient.Reconnect();
                });
                return Task.CompletedTask;
            }
        );

        await deliver();
        start.SetResult();
        await child!.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(2, fixture.FiksIOClientFactoryMock.Invocations.Count);
    }

    [Fact]
    public async Task FirstSubscription_ReplacesAnOpenConnectionCreatedByReconnect()
    {
        await using var fixture = TestFixture.Create(services => services.AddFiksIOClient());
        var first = new Mock<KS.Fiks.IO.Client.IFiksIOClient>();
        first.Setup(x => x.IsOpenAsync()).ReturnsAsync(true);
        fixture
            .FiksIOClientFactoryMock.Setup(x =>
                x.CreateClient(It.IsAny<ExternalFiksIOConfiguration>(), It.IsAny<IAmqpWatcher>())
            )
            .ReturnsAsync(first.Object);
        await fixture.FiksIOClient.Reconnect();

        var replacement = new Mock<KS.Fiks.IO.Client.IFiksIOClient>();
        await Subscribe(fixture, _ => Task.CompletedTask, client: replacement);

        first.Verify(x => x.DisposeAsync(), Times.Once);
        Assert.Same(replacement.Object, fixture.FiksIOClient.GetUnderlyingFiksIOClient());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Send_DuringReload_WorkerAndListenerUseCurrentCredentialsWithoutWaitingForAmqp(
        bool replacementReady
    )
    {
        var api = new RealFiksIO();
        await using var fixture = CreateWithReloadableSettings(out var reload, api);
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var listener = new TaskCompletionSource<FiksIOMessageResponse>(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        var deliver = await Subscribe(
            fixture,
            async _ =>
            {
                await start.Task;
                listener.SetResult(await fixture.FiksIOClient.SendMessage(Request()));
            }
        );
        await deliver();
        var replacement = new TaskCompletionSource<KS.Fiks.IO.Client.IFiksIOClient>(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        fixture
            .FiksIOClientFactoryMock.Setup(x =>
                x.CreateClient(It.IsAny<ExternalFiksIOConfiguration>(), It.IsAny<IAmqpWatcher>())
            )
            .Returns(replacement.Task);
        var rotated = TestHelpers.DefaultFiksIOSettings with
        {
            AccountId = Guid.NewGuid(),
            IntegrationPassword = "rotated",
        };
        if (replacementReady)
            replacement.SetResult(Mock.Of<KS.Fiks.IO.Client.IFiksIOClient>());
        reload(rotated);
        try
        {
            var result = await fixture.FiksIOClient.SendMessage(Request()).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(rotated.AccountId, result.Sender);
            Assert.Equal(rotated.IntegrationPassword, api.IntegrationPassword);
        }
        finally
        {
            if (!replacementReady)
                replacement.SetResult(Mock.Of<KS.Fiks.IO.Client.IFiksIOClient>());
            start.SetResult();
        }
        var reply = await listener.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(rotated.AccountId, reply.Sender);
        Assert.Equal(rotated.IntegrationPassword, api.IntegrationPassword);
    }

    [Fact]
    public async Task Send_AfterFailedSettingsReload_UsesNewCredentialsWithoutRetryingAmqp()
    {
        var api = new RealFiksIO();
        await using var fixture = CreateWithReloadableSettings(out var reload, api);
        var connected = new Mock<KS.Fiks.IO.Client.IFiksIOClient>();
        connected.Setup(x => x.IsOpenAsync()).ReturnsAsync(true);
        var deliver = await Subscribe(
            fixture,
            async _ => await fixture.FiksIOClient.SendMessage(Request()),
            client: connected
        );
        fixture
            .FiksIOClientFactoryMock.Setup(x =>
                x.CreateClient(It.IsAny<ExternalFiksIOConfiguration>(), It.IsAny<IAmqpWatcher>())
            )
            .ThrowsAsync(new FiksIOException("AMQP unavailable"));

        reload(TestHelpers.DefaultFiksIOSettings with { IntegrationPassword = "rotated" });
        await deliver();
        await fixture.FiksIOClient.WaitForDelivery().WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal("rotated", api.IntegrationPassword);
        Assert.Equal(2, fixture.FiksIOClientFactoryMock.Invocations.Count);
        Assert.False(await fixture.FiksIOClient.IsHealthy());
    }

    [Fact]
    public async Task Reload_ReplacesTheClientOnlyWhenFiksSettingsChange()
    {
        await using var fixture = CreateWithReloadableSettings(out var reload, new RealFiksIO());
        var original = new Mock<KS.Fiks.IO.Client.IFiksIOClient>();
        var replacement = new Mock<KS.Fiks.IO.Client.IFiksIOClient>();
        fixture
            .FiksIOClientFactoryMock.SetupSequence(x =>
                x.CreateClient(It.IsAny<ExternalFiksIOConfiguration>(), It.IsAny<IAmqpWatcher>())
            )
            .ReturnsAsync(original.Object)
            .ReturnsAsync(replacement.Object);

        await fixture.FiksIOClient.Reconnect();
        reload(TestHelpers.DefaultFiksIOSettings);
        Assert.Same(original.Object, fixture.FiksIOClient.GetUnderlyingFiksIOClient());

        reload(TestHelpers.DefaultFiksIOSettings with { IntegrationPassword = "rotated" });
        Assert.Same(replacement.Object, fixture.FiksIOClient.GetUnderlyingFiksIOClient());
        original.Verify(x => x.DisposeAsync(), Times.Once);
        replacement.Verify(x => x.DisposeAsync(), Times.Never);
        Assert.Equal(2, fixture.FiksIOClientFactoryMock.Invocations.Count);
    }

    private static TestFixture CreateWithReloadableSettings(out Action<FiksIOSettings> reload, RealFiksIO api)
    {
        var settings = TestHelpers.DefaultFiksIOSettings;
        Action<FiksIOSettings, string?>? onChange = null;
        var options = new Mock<IOptionsMonitor<FiksIOSettings>>();
        options.Setup(x => x.CurrentValue).Returns(() => settings);
        options
            .Setup(x => x.OnChange(It.IsAny<Action<FiksIOSettings, string?>>()))
            .Callback((Action<FiksIOSettings, string?> callback) => onChange = callback);
        reload = value =>
        {
            settings = value;
            onChange!(value, null);
        };
        return api.CreateFixture(services => services.AddSingleton(options.Object));
    }

    [Fact]
    public async Task ChannelShutdown_SkipsADeliveryQueuedBehindTheRunningListener()
    {
        await using var fixture = TestFixture.Create(services => services.AddFiksIOClient());
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        var deliver = await Subscribe(
            fixture,
            async message =>
            {
                calls++;
                await message.Responder.Ack();
                await finish.Task;
            }
        );

        await deliver();
        await deliver();
        await FirstWatcher(fixture)
            .HandleChannelShutdown(
                this,
                new ShutdownEventArgs(RabbitMQ.Client.ShutdownInitiator.Peer, 320, "channel closed")
            );
        finish.SetResult();
        await fixture.FiksIOClient.WaitForDelivery().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task Dispose_IgnoresLateDeliveries()
    {
        await using var fixture = TestFixture.Create(services => services.AddFiksIOClient());
        var listener = new Mock<Func<FiksIOReceivedMessage, Task>>();
        var deliver = await Subscribe(fixture, listener.Object);
        await fixture.FiksIOClient.DisposeAsync();

        await deliver();
        await fixture.FiksIOClient.WaitForDelivery().WaitAsync(TimeSpan.FromSeconds(5));
        listener.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ListenerFailure_BeforeSettlement_LogsAndRequeuesAfterBackoff()
    {
        var time = new FakeTimeProvider();
        var logger = new Mock<ILogger<FiksIOClient>>();
        await using var fixture = TestFixture.Create(services =>
        {
            services.AddFiksIOClient();
            services.AddSingleton(logger.Object);
            services.AddSingleton<TimeProvider>(time);
        });
        var responder = new Mock<ISvarSender>();
        var deliver = await Subscribe(fixture, _ => throw new IOException(), responder.Object);

        await deliver();
        responder.VerifyNoOtherCalls();
        time.Advance(TimeSpan.FromSeconds(5));
        await fixture.FiksIOClient.WaitForDelivery().WaitAsync(TimeSpan.FromSeconds(5));

        responder.Verify(x => x.RejectWithRequeueAsync(), Times.Once);
        responder.VerifyNoOtherCalls();
        Assert.Single(fixture.FiksIOClientFactoryMock.Invocations);
        logger.Verify(
            TestHelpers.MatchLogEntry(LogLevel.Error, "Fiks IO message listener failed", logger.Object),
            Times.Once
        );
    }

    [Theory]
    [InlineData("ack")]
    [InlineData("nack")]
    [InlineData("reject")]
    public async Task ListenerFailure_AfterSettlement_DoesNotAnswerTwiceOrReconnect(string answer)
    {
        await using var fixture = TestFixture.Create(services => services.AddFiksIOClient());
        var responder = new Mock<ISvarSender>();
        var deliver = await Subscribe(
            fixture,
            async message =>
            {
                var copy = message.Responder with { };
                await (
                    answer switch
                    {
                        "ack" => copy.Ack(),
                        "nack" => copy.Nack(),
                        _ => copy.RejectWithRequeue(),
                    }
                );
                throw new IOException();
            },
            responder.Object
        );

        await deliver();
        await fixture.FiksIOClient.WaitForDelivery().WaitAsync(TimeSpan.FromSeconds(2));

        Assert.Single(responder.Invocations);
        Assert.Null(FirstWatcher(fixture).Recovery);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ListenerFailure_FailedSettlement_RecoversWithoutAnsweringAgain(bool fallback)
    {
        var time = new FakeTimeProvider();
        await using var fixture = TestFixture.Create(services =>
        {
            services.AddFiksIOClient();
            services.AddSingleton<TimeProvider>(time);
        });
        var responder = new Mock<ISvarSender>();
        responder.Setup(x => x.AckAsync()).ThrowsAsync(new IOException());
        responder.Setup(x => x.RejectWithRequeueAsync()).Throws(new IOException());
        var deliver = await Subscribe(
            fixture,
            m => fallback ? throw new IOException() : m.Responder.Ack(),
            responder.Object
        );
        var replacement = new Mock<KS.Fiks.IO.Client.IFiksIOClient>();
        fixture
            .FiksIOClientFactoryMock.Setup(x =>
                x.CreateClient(It.IsAny<ExternalFiksIOConfiguration>(), It.IsAny<IAmqpWatcher>())
            )
            .ReturnsAsync(replacement.Object);

        await deliver();
        time.Advance(TimeSpan.FromSeconds(5));
        await fixture.FiksIOClient.WaitForDelivery().WaitAsync(TimeSpan.FromSeconds(5));
        await FirstWatcher(fixture).Recovery!.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Single(responder.Invocations);
        replacement.Verify(x => x.NewSubscriptionAsync(It.IsAny<Func<MottattMeldingArgs, Task>>(), null), Times.Once);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PendingAckFailure_RecoversOnlyIfTheDeliveryIsStillLive(bool channelLost)
    {
        await using var fixture = TestFixture.Create(services => services.AddFiksIOClient());
        var responder = new Mock<ISvarSender>();
        var ack = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        responder.Setup(x => x.AckAsync()).Returns(ack.Task);
        Task? answering = null;
        var deliver = await Subscribe(
            fixture,
            message =>
            {
                answering = message.Responder.Ack();
                throw new IOException();
            },
            responder.Object
        );

        await deliver();
        await fixture.FiksIOClient.WaitForDelivery().WaitAsync(TimeSpan.FromSeconds(2));
        var watcher = FirstWatcher(fixture);
        if (channelLost)
            await watcher.HandleChannelShutdown(
                this,
                new ShutdownEventArgs(RabbitMQ.Client.ShutdownInitiator.Peer, 320, "channel closed")
            );

        ack.SetException(new IOException());
        await Assert.ThrowsAsync<IOException>(() => answering!);
        if (channelLost)
            Assert.Null(watcher.Recovery);
        else
            await watcher.Recovery!.WaitAsync(TimeSpan.FromSeconds(10));

        responder.Verify(x => x.AckAsync(), Times.Once);
        responder.VerifyNoOtherCalls();
        Assert.Equal(channelLost ? 1 : 2, fixture.FiksIOClientFactoryMock.Invocations.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ListenerFailure_DuringBackoff_ChannelLossOrDisposalSkipsRequeue(bool dispose)
    {
        var time = new FakeTimeProvider();
        await using var fixture = TestFixture.Create(services =>
        {
            services.AddFiksIOClient();
            services.AddSingleton<TimeProvider>(time);
        });
        var responder = new Mock<ISvarSender>();
        var deliver = await Subscribe(fixture, _ => throw new IOException(), responder.Object);
        await deliver();

        if (dispose)
            await fixture.FiksIOClient.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        else
            await FirstWatcher(fixture)
                .HandleChannelShutdown(
                    this,
                    new ShutdownEventArgs(RabbitMQ.Client.ShutdownInitiator.Peer, 320, "channel closed")
                );
        await fixture.FiksIOClient.WaitForDelivery().WaitAsync(TimeSpan.FromSeconds(5));

        responder.VerifyNoOtherCalls();
        Assert.Null(FirstWatcher(fixture).Recovery);
    }

    [Theory]
    [InlineData("reconnect")]
    [InlineData("subscribe")]
    [InlineData("dispose")]
    public async Task Listener_RejectsLifecycleChangesThatWouldWaitForItself(string operation)
    {
        await using var fixture = TestFixture.Create(services => services.AddFiksIOClient());
        var client = fixture.FiksIOClient;
        var result = new TaskCompletionSource<Exception?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var deliver = await Subscribe(
            fixture,
            async message =>
            {
                await message.Responder.Ack();
                result.SetResult(
                    await Record.ExceptionAsync(async () =>
                    {
                        Task change = operation switch
                        {
                            "reconnect" => client.Reconnect(),
                            "subscribe" => client.OnMessageReceived(_ => Task.CompletedTask),
                            "dispose" => client.DisposeAsync().AsTask(),
                            _ => throw new ArgumentOutOfRangeException(nameof(operation)),
                        };
                        await change.WaitAsync(TimeSpan.FromSeconds(2));
                    })
                );
            }
        );

        await deliver();
        Assert.IsType<InvalidOperationException>(await result.Task.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    private static async Task<Func<Task>> Subscribe(
        TestFixture fixture,
        Func<FiksIOReceivedMessage, Task> listener,
        ISvarSender? responder = null,
        Mock<KS.Fiks.IO.Client.IFiksIOClient>? client = null
    )
    {
        client ??= new Mock<KS.Fiks.IO.Client.IFiksIOClient>();
        fixture
            .FiksIOClientFactoryMock.Setup(x =>
                x.CreateClient(It.IsAny<ExternalFiksIOConfiguration>(), It.IsAny<IAmqpWatcher>())
            )
            .ReturnsAsync(client.Object);
        await fixture.FiksIOClient.OnMessageReceived(listener);
        var handler = Assert.IsType<Func<MottattMeldingArgs, Task>>(client.Invocations.Single().Arguments[0]);
        return () =>
            handler(new MottattMeldingArgs(Mock.Of<IMottattMelding>(), responder ?? Mock.Of<ISvarSender>()))
                .WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Reconnect_WaitsForTheCurrentDeliveryAndIgnoresLateDeliveriesFromTheRetiredClient()
    {
        await using var fixture = TestFixture.Create(services => services.AddFiksIOClient());
        var first = new Mock<KS.Fiks.IO.Client.IFiksIOClient>();
        var replacement = new Mock<KS.Fiks.IO.Client.IFiksIOClient>();
        fixture
            .FiksIOClientFactoryMock.SetupSequence(x =>
                x.CreateClient(It.IsAny<ExternalFiksIOConfiguration>(), It.IsAny<IAmqpWatcher>())
            )
            .ReturnsAsync(first.Object)
            .ReturnsAsync(replacement.Object);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await fixture.FiksIOClient.OnMessageReceived(async message =>
        {
            await finish.Task;
            await message.Responder.Ack();
        });
        var handler = Assert.IsType<Func<MottattMeldingArgs, Task>>(first.Invocations.Single().Arguments[0]);
        var responder = new Mock<ISvarSender>();
        var args = new MottattMeldingArgs(Mock.Of<IMottattMelding>(), responder.Object);
        var delivery = handler(args);
        var reconnect = fixture.FiksIOClient.Reconnect();
        try
        {
            first.Verify(x => x.DisposeAsync(), Times.Never);
        }
        finally
        {
            finish.SetResult();
        }

        await Task.WhenAll(delivery, reconnect).WaitAsync(TimeSpan.FromSeconds(10));
        first.Verify(x => x.DisposeAsync(), Times.Once);
        await handler(args);
        responder.Verify(x => x.AckAsync(), Times.Once);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BrokerCancel_DuringRecoveryOrManualReconnect_CreatesOnlyOneReplacement(bool recovering)
    {
        await using var fixture = TestFixture.Create(services => services.AddFiksIOClient());
        var creating = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var replacement = new TaskCompletionSource<KS.Fiks.IO.Client.IFiksIOClient>(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        fixture
            .FiksIOClientFactoryMock.SetupSequence(x =>
                x.CreateClient(It.IsAny<ExternalFiksIOConfiguration>(), It.IsAny<IAmqpWatcher>())
            )
            .ReturnsAsync(Mock.Of<KS.Fiks.IO.Client.IFiksIOClient>())
            .Returns(() =>
            {
                creating.SetResult();
                return replacement.Task;
            });

        await fixture.FiksIOClient.OnMessageReceived(_ => Task.CompletedTask);
        var watcher = FirstWatcher(fixture);
        Task reconnect = recovering ? watcher.HandleBasicChannelCancel("consumer") : fixture.FiksIOClient.Reconnect();
        try
        {
            await creating.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Task? recovery = watcher.Recovery;
            await watcher.HandleBasicChannelCancel("consumer");
            if (recovering)
                Assert.Same(recovery, watcher.Recovery);
        }
        finally
        {
            replacement.SetResult(Mock.Of<KS.Fiks.IO.Client.IFiksIOClient>());
        }

        await reconnect;
        Assert.NotNull(watcher.Recovery);
        await watcher.Recovery.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(2, fixture.FiksIOClientFactoryMock.Invocations.Count);
    }

    [Fact]
    public async Task BrokerCancel_ReportsHealthyWhileResubscribing()
    {
        await using var fixture = TestFixture.Create(services => services.AddFiksIOClient());
        var first = new Mock<KS.Fiks.IO.Client.IFiksIOClient>();
        var replacement = new Mock<KS.Fiks.IO.Client.IFiksIOClient>();
        var subscribing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var subscribed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        replacement
            .Setup(x => x.NewSubscriptionAsync(It.IsAny<Func<MottattMeldingArgs, Task>>(), null))
            .Callback(() => subscribing.SetResult())
            .Returns(subscribed.Task);
        fixture
            .FiksIOClientFactoryMock.SetupSequence(x =>
                x.CreateClient(It.IsAny<ExternalFiksIOConfiguration>(), It.IsAny<IAmqpWatcher>())
            )
            .ReturnsAsync(first.Object)
            .ReturnsAsync(replacement.Object);

        await fixture.FiksIOClient.OnMessageReceived(_ => Task.CompletedTask);
        var watcher = FirstWatcher(fixture);
        await watcher.HandleBasicChannelCancel("consumer");
        try
        {
            await subscribing.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.True(await fixture.FiksIOClient.IsHealthy());
        }
        finally
        {
            subscribed.SetResult();
        }
        await watcher.Recovery!.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task BrokerCancel_ReplacesAnOpenClientAndRestoresTheSubscription()
    {
        await using var fixture = TestFixture.Create(services => services.AddFiksIOClient());
        var first = new Mock<KS.Fiks.IO.Client.IFiksIOClient>();
        first.Setup(x => x.IsOpenAsync()).ReturnsAsync(true);
        var replacement = new Mock<KS.Fiks.IO.Client.IFiksIOClient>();
        fixture
            .FiksIOClientFactoryMock.SetupSequence(x =>
                x.CreateClient(It.IsAny<ExternalFiksIOConfiguration>(), It.IsAny<IAmqpWatcher>())
            )
            .ReturnsAsync(first.Object)
            .ReturnsAsync(replacement.Object);

        await fixture.FiksIOClient.OnMessageReceived(_ => Task.CompletedTask);
        var watcher = FirstWatcher(fixture);
        await watcher.HandleBasicChannelCancel("consumer");
        await watcher.Recovery!.WaitAsync(TimeSpan.FromSeconds(10));

        replacement.Verify(x => x.NewSubscriptionAsync(It.IsAny<Func<MottattMeldingArgs, Task>>(), null), Times.Once);
        first.Verify(x => x.DisposeAsync(), Times.Once);
    }

    [Fact]
    public async Task BrokerCancel_ReturnsBeforeRecoveryAndLeavesTheOpenConnectionUnhealthyIfRecoveryFails()
    {
        await using var fixture = TestFixture.Create(services => services.AddFiksIOClient());
        var client = new Mock<KS.Fiks.IO.Client.IFiksIOClient>();
        client.Setup(x => x.IsOpenAsync()).ReturnsAsync(true);
        var creation = new TaskCompletionSource<KS.Fiks.IO.Client.IFiksIOClient>(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        fixture
            .FiksIOClientFactoryMock.SetupSequence(x =>
                x.CreateClient(It.IsAny<ExternalFiksIOConfiguration>(), It.IsAny<IAmqpWatcher>())
            )
            .ReturnsAsync(client.Object)
            .Returns(creation.Task);

        await fixture.FiksIOClient.OnMessageReceived(_ => Task.CompletedTask);
        var watcher = FirstWatcher(fixture);
        try
        {
            await watcher.HandleBasicChannelCancel("consumer").WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(await fixture.FiksIOClient.IsHealthy());
        }
        finally
        {
            creation.SetException(new IOException());
        }
        await watcher.Recovery!.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.False(await fixture.FiksIOClient.IsHealthy());
    }

    private static FiksIOAmqpWatcher FirstWatcher(TestFixture fixture) =>
        Assert.IsType<FiksIOAmqpWatcher>(fixture.FiksIOClientFactoryMock.Invocations[0].Arguments[1]);

    [Fact]
    public async Task Reconnect_WhenResubscribingFails_AnOpenConnectionStillNeedsRecovery()
    {
        await using var fixture = TestFixture.Create(services => services.AddFiksIOClient());
        var client = new Mock<KS.Fiks.IO.Client.IFiksIOClient>();
        client.Setup(x => x.IsOpenAsync()).ReturnsAsync(true);
        fixture
            .FiksIOClientFactoryMock.Setup(x =>
                x.CreateClient(It.IsAny<ExternalFiksIOConfiguration>(), It.IsAny<IAmqpWatcher>())
            )
            .ReturnsAsync(client.Object);
        await fixture.FiksIOClient.OnMessageReceived(_ => Task.CompletedTask);
        client
            .Setup(x => x.NewSubscriptionAsync(It.IsAny<Func<MottattMeldingArgs, Task>>(), null))
            .ThrowsAsync(new IOException());

        await Assert.ThrowsAsync<IOException>(fixture.FiksIOClient.Reconnect);

        Assert.False(await fixture.FiksIOClient.IsHealthy());
    }

    [Fact]
    public async Task InitializeFiksIOClient_SubscribesToEvents()
    {
        // Arrange
        Func<MottattMeldingArgs, Task>? capturedInternalMessageReceivedHandler = null;
        FiksIOReceivedMessage? capturedReceivedMessage = null;
        Func<FiksIOReceivedMessage, Task> messageListener = x =>
        {
            capturedReceivedMessage = x;
            return Task.CompletedTask;
        };

        var externalFiksIOClientMock = new Mock<KS.Fiks.IO.Client.IFiksIOClient>();
        var fixture = TestFixture.Create(services => services.AddFiksIOClient());

        fixture
            .FiksIOClientFactoryMock.Setup(x =>
                x.CreateClient(It.IsAny<ExternalFiksIOConfiguration>(), It.IsAny<IAmqpWatcher>())
            )
            .ReturnsAsync(externalFiksIOClientMock.Object);

        externalFiksIOClientMock
            .Setup(x =>
                x.NewSubscriptionAsync(
                    It.IsAny<Func<MottattMeldingArgs, Task>>(),
                    It.IsAny<Func<ConsumerEventArgs, Task>>()
                )
            )
            .Returns(
                (Func<MottattMeldingArgs, Task> onReceived, Func<ConsumerEventArgs, Task> onCancelled) =>
                {
                    capturedInternalMessageReceivedHandler = onReceived;

                    return Task.CompletedTask;
                }
            );

        Mock<ISvarSender> svarSenderMock = new();
        svarSenderMock.Setup(x => x.AckAsync()).Verifiable(Times.Once);

        MottattMeldingArgs mottattMeldingArgs = new(
            Mock.Of<IMottattMelding>(x => x.MeldingId == Guid.Parse("0810fb93-c0a8-4d51-9587-80619fbe6b21")),
            svarSenderMock.Object
        );

        // Act
        await fixture.FiksIOClient.OnMessageReceived(messageListener);
        await capturedInternalMessageReceivedHandler!.Invoke(mottattMeldingArgs);
        await capturedReceivedMessage!.Responder.Ack();

        // Assert
        Assert.NotNull(capturedReceivedMessage);
        Assert.NotNull(capturedInternalMessageReceivedHandler);
        Assert.Equal("0810fb93-c0a8-4d51-9587-80619fbe6b21", capturedReceivedMessage.Message.MessageId.ToString());
        svarSenderMock.Verify();
    }

    private sealed record FiksIOConfigurationExtract
    {
        public required string ApiScheme { get; init; }
        public required string ApiHost { get; init; }
        public required int ApiPort { get; init; }
        public required string AmqpHost { get; init; }
        public required int AmqpPort { get; init; }
        public required string ApplicationName { get; init; }
        public required int PrefetchCount { get; init; }
        public required Guid IntegrationId { get; init; }
        public required string IntegrationPassord { get; init; }
        public required string IntegrationScope { get; init; }
        public required Guid AccountId { get; init; }
        public required IEnumerable<string> AccountPrivateKey { get; init; }

        public static FiksIOConfigurationExtract Create(ExternalFiksIOConfiguration config) =>
            new()
            {
                ApiScheme = config.ApiConfiguration.Scheme,
                ApiHost = config.ApiConfiguration.Host,
                ApiPort = config.ApiConfiguration.Port,
                AmqpHost = config.AmqpConfiguration.Host,
                AmqpPort = config.AmqpConfiguration.Port,
                ApplicationName = config.AmqpConfiguration.ApplicationName,
                PrefetchCount = config.AmqpConfiguration.PrefetchCount,
                IntegrationId = config.IntegrasjonConfiguration.IntegrasjonId,
                IntegrationPassord = config.IntegrasjonConfiguration.IntegrasjonPassord,
                IntegrationScope = config.IntegrasjonConfiguration.Scope,
                AccountId = config.KontoConfiguration.KontoId,
                AccountPrivateKey = config.KontoConfiguration.PrivatNokler.Select(x => x[..50] + "..."),
            };
    };
}
