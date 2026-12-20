using System.Text.Json;
using Altinn.App.Clients.Fiks.Exceptions;
using Altinn.App.Clients.Fiks.Extensions;
using Altinn.App.Clients.Fiks.FiksIO;
using Altinn.App.Clients.Fiks.FiksIO.Models;
using KS.Fiks.IO.Client.Amqp;
using KS.Fiks.IO.Client.Models;
using KS.Fiks.IO.Client.Send;
using KS.Fiks.IO.Crypto.Models;
using KS.Fiks.IO.Send.Client.Models;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Configuration.Memory;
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
        var result = await ((FiksIOClient)fixture.FiksIOClient).InitializeFiksIOClient();

        // Assert
        Assert.Same(externalFiksIOClientMock.Object, result);
        Assert.NotNull(capturedConfig);
        fixture.FiksIOClientFactoryMock.Verify();

        await Verify(
                JsonSerializer.Serialize(FiksIOConfigurationExtract.Create(capturedConfig), _jsonSerializerOptions)
            )
            .UseDefaultSettings(environment);
    }

    [Theory]
    [InlineData(1, "https://custom-api.fiks.test", "amqp://custom-amqp.fiks.test")]
    [InlineData(2, "http://custom-api.fiks.test", "ignored://custom-amqp.fiks.test")]
    [InlineData(3, "https://custom-api.fiks.test:1234", "amqp://custom-amqp.fiks.test:1234")]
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
        var result = await ((FiksIOClient)fixture.FiksIOClient).InitializeFiksIOClient();

        // Assert
        Assert.Same(externalFiksIOClientMock.Object, result);
        Assert.NotNull(capturedConfig);
        fixture.FiksIOClientFactoryMock.Verify();

        await Verify(
                JsonSerializer.Serialize(FiksIOConfigurationExtract.Create(capturedConfig), _jsonSerializerOptions)
            )
            .UseDefaultSettings(testId);
    }

    [Fact]
    public async Task InitialiseFiksIOClient_DisposesAndSubscribesToEvents()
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
        await ((FiksIOClient)fixture.FiksIOClient).InitializeFiksIOClient();

        // Assert
        fixture.FiksIOClientFactoryMock.Verify();
        externalFiksIOClientMock.Verify();
    }

    [Fact]
    public async Task InitialiseFiksIOClient_WhenCreatingTheReplacementFails_KeepsTheExistingClient()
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

        await fixture.FiksIOClient.InitializeFiksIOClient();

        // Act
        await Assert.ThrowsAsync<FiksIOException>(() => fixture.FiksIOClient.InitializeFiksIOClient());

        // Assert
        Assert.Same(existingClientMock.Object, fixture.FiksIOClient.GetUnderlyingFiksIOClient());
        Assert.True(await fixture.FiksIOClient.IsHealthy());
        existingClientMock.Verify();
    }

    /// <summary>
    /// Creating a client opens an AMQP connection and, since Fiks IO client 8, first reads the catalog, so it can
    /// outlast a caller's deadline. The client it then produces is nobody's, and must not keep its connection.
    /// </summary>
    [Fact]
    public async Task InitialiseFiksIOClient_AClientCreatedAfterTheCallerGaveUp_IsDisposed()
    {
        // Arrange
        var lateClientMock = new Mock<KS.Fiks.IO.Client.IFiksIOClient>();
        var disposed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lateClientMock
            .Setup(x => x.DisposeAsync())
            .Returns(() =>
            {
                disposed.TrySetResult();
                return ValueTask.CompletedTask;
            });
        var creation = new TaskCompletionSource<KS.Fiks.IO.Client.IFiksIOClient>(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        await using var fixture = TestFixture.Create(services => services.AddFiksIOClient());
        fixture
            .FiksIOClientFactoryMock.Setup(x =>
                x.CreateClient(It.IsAny<ExternalFiksIOConfiguration>(), It.IsAny<IAmqpWatcher>())
            )
            .Returns(creation.Task);
        using var deadline = new CancellationTokenSource();

        // Act
        Task initializing = fixture.FiksIOClient.InitializeFiksIOClient(cancellationToken: deadline.Token);
        await deadline.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => initializing);
        creation.SetResult(lateClientMock.Object);

        // Assert
        await disposed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Null(fixture.FiksIOClient.GetUnderlyingFiksIOClient());
    }

    [Fact]
    public async Task InitialiseFiksIOClient_WhenRetiringTheOldClientFails_StillReturnsTheReplacement()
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

        await fixture.FiksIOClient.InitializeFiksIOClient();

        // Act
        var result = await fixture.FiksIOClient.InitializeFiksIOClient();

        // Assert
        Assert.Same(replacementClientMock.Object, result);
        Assert.Same(replacementClientMock.Object, fixture.FiksIOClient.GetUnderlyingFiksIOClient());
    }

    [Fact]
    public async Task PausedSubscription_IgnoresLateCancellationFromTheRetiredClient()
    {
        await using var fixture = TestFixture.Create(services => services.AddFiksIOClient());
        await PauseAfterSubscribing(fixture);
        var watcher = FirstWatcher(fixture);

        await watcher.HandleBasicChannelCancel("retired");
        Assert.Null(watcher.Recovery);

        Assert.Single(fixture.FiksIOClientFactoryMock.Invocations);
    }

    [Fact]
    public async Task PausedSubscription_AllowsSendingWithoutConsuming()
    {
        await using var fixture = TestFixture.Create(services => services.AddFiksIOClient());
        var sender = await PauseAfterSubscribing(fixture);
        var (request, response) = MessageRequestAndResponseFactory();
        sender
            .Setup(x => x.Send(It.IsAny<MeldingRequest>(), It.IsAny<IList<IPayload>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(response);

        var sent = await fixture.FiksIOClient.SendMessage(request);

        Assert.Equal(response.MeldingId, sent.MessageId);
        sender.Verify(x => x.NewSubscriptionAsync(It.IsAny<Func<MottattMeldingArgs, Task>>(), null), Times.Never);
    }

    [Fact]
    public async Task PausedSubscription_ReconnectDoesNotSubscribe()
    {
        await using var fixture = TestFixture.Create(services => services.AddFiksIOClient());
        var replacement = await PauseAfterSubscribing(fixture);

        await fixture.FiksIOClient.Reconnect();

        replacement.Verify(x => x.NewSubscriptionAsync(It.IsAny<Func<MottattMeldingArgs, Task>>(), null), Times.Never);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Resume_OnlyReusesAnOpenConnection(bool open)
    {
        await using var fixture = TestFixture.Create(services => services.AddFiksIOClient());
        var sender = await PauseAfterSubscribing(fixture);
        await fixture.FiksIOClient.InitializeFiksIOClient();
        sender.Setup(x => x.IsOpenAsync()).ReturnsAsync(open);
        var replacement = new Mock<KS.Fiks.IO.Client.IFiksIOClient>();
        fixture
            .FiksIOClientFactoryMock.Setup(x =>
                x.CreateClient(It.IsAny<ExternalFiksIOConfiguration>(), It.IsAny<IAmqpWatcher>())
            )
            .ReturnsAsync(replacement.Object);

        await fixture.FiksIOClient.OnMessageReceived(_ => Task.CompletedTask);

        sender.Verify(
            x => x.NewSubscriptionAsync(It.IsAny<Func<MottattMeldingArgs, Task>>(), null),
            open ? Times.Once : Times.Never
        );
        replacement.Verify(
            x => x.NewSubscriptionAsync(It.IsAny<Func<MottattMeldingArgs, Task>>(), null),
            open ? Times.Never : Times.Once
        );
    }

    private static async Task<Mock<KS.Fiks.IO.Client.IFiksIOClient>> PauseAfterSubscribing(TestFixture fixture)
    {
        var next = new Mock<KS.Fiks.IO.Client.IFiksIOClient>();
        fixture
            .FiksIOClientFactoryMock.SetupSequence(x =>
                x.CreateClient(It.IsAny<ExternalFiksIOConfiguration>(), It.IsAny<IAmqpWatcher>())
            )
            .ReturnsAsync(Mock.Of<KS.Fiks.IO.Client.IFiksIOClient>())
            .ReturnsAsync(next.Object);
        await fixture.FiksIOClient.OnMessageReceived(_ => Task.CompletedTask);
        await fixture.FiksIOClient.PauseSubscription();
        return next;
    }

    [Fact]
    public async Task SendMessage_WithValidRequest_ReturnsSuccessResponse()
    {
        // Arrange
        var externalFiksIOClientMock = new Mock<KS.Fiks.IO.Client.IFiksIOClient>(MockBehavior.Strict);
        var fixture = TestFixture.Create(services => services.AddFiksIOClient());
        var (messageRequest, messageResponse) = MessageRequestAndResponseFactory();
        MeldingRequest? capturedRequest = null;

        fixture
            .FiksIOClientFactoryMock.Setup(x =>
                x.CreateClient(It.IsAny<ExternalFiksIOConfiguration>(), It.IsAny<IAmqpWatcher>())
            )
            .ReturnsAsync(externalFiksIOClientMock.Object);
        externalFiksIOClientMock
            .Setup(x => x.Send(It.IsAny<MeldingRequest>(), It.IsAny<IList<IPayload>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                (MeldingRequest request, IList<IPayload> _, CancellationToken _) =>
                {
                    capturedRequest = request;
                    return messageResponse;
                }
            )
            .Verifiable(Times.Once);

        // Act
        var result = await fixture.FiksIOClient.SendMessage(messageRequest);

        // Assert
        Assert.NotNull(result);
        Assert.NotNull(capturedRequest);
        Assert.Equal(fixture.FiksIOClient.AccountSettings.AccountId, capturedRequest.AvsenderKontoId);
        Assert.Equal(messageRequest.MessageType, capturedRequest.MeldingType);
        Assert.Equal(messageRequest.Recipient, capturedRequest.MottakerKontoId);
        Assert.Equal(messageRequest.CorrelationId, capturedRequest.KlientKorrelasjonsId.FromUrlSafeBase64());
        externalFiksIOClientMock.Verify();
    }

    [Fact]
    public async Task SendMessage_WhenClientNullOrNotOpen_InitializesNewClient()
    {
        // Arrange
        var externalFiksIOClientMock1 = new Mock<KS.Fiks.IO.Client.IFiksIOClient>();
        var externalFiksIOClientMock2 = new Mock<KS.Fiks.IO.Client.IFiksIOClient>();
        var fixture = TestFixture.Create(services => services.AddFiksIOClient());
        var (messageRequest, messageResponse) = MessageRequestAndResponseFactory();

        externalFiksIOClientMock1.Setup(x => x.IsOpenAsync()).ReturnsAsync(false);
        externalFiksIOClientMock1
            .Setup(x => x.Send(It.IsAny<MeldingRequest>(), It.IsAny<IList<IPayload>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(messageResponse)
            .Verifiable(Times.Once);
        externalFiksIOClientMock2.Setup(x => x.IsOpenAsync()).ReturnsAsync(true).Verifiable(Times.Once);
        externalFiksIOClientMock2
            .Setup(x => x.Send(It.IsAny<MeldingRequest>(), It.IsAny<IList<IPayload>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(messageResponse)
            .Verifiable(Times.Exactly(2));
        fixture
            .FiksIOClientFactoryMock.SetupSequence(x =>
                x.CreateClient(It.IsAny<ExternalFiksIOConfiguration>(), It.IsAny<IAmqpWatcher>())
            )
            .ReturnsAsync(externalFiksIOClientMock1.Object)
            .ReturnsAsync(externalFiksIOClientMock2.Object);

        // Act
        await fixture.FiksIOClient.SendMessage(messageRequest);
        await fixture.FiksIOClient.SendMessage(messageRequest);
        await fixture.FiksIOClient.SendMessage(messageRequest);

        // Assert
        externalFiksIOClientMock1.Verify();
        externalFiksIOClientMock2.Verify();
        fixture.FiksIOClientFactoryMock.Verify();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ConcurrentSends_ShareOneInitialization(bool subscribed)
    {
        await using var fixture = TestFixture.Create(services => services.AddFiksIOClient());
        var creating = new TaskCompletionSource<KS.Fiks.IO.Client.IFiksIOClient>(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        var current = new Mock<KS.Fiks.IO.Client.IFiksIOClient>();
        var (request, response) = MessageRequestAndResponseFactory();
        current.Setup(x => x.IsOpenAsync()).ReturnsAsync(true);
        current
            .Setup(x => x.Send(It.IsAny<MeldingRequest>(), It.IsAny<IList<IPayload>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(response);
        if (subscribed)
            await Subscribe(fixture, _ => Task.CompletedTask);
        fixture
            .FiksIOClientFactoryMock.Setup(x =>
                x.CreateClient(It.IsAny<ExternalFiksIOConfiguration>(), It.IsAny<IAmqpWatcher>())
            )
            .Returns(creating.Task);

        var first = fixture.FiksIOClient.SendMessage(request);
        var second = fixture.FiksIOClient.SendMessage(request);
        creating.SetResult(current.Object);

        await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(subscribed ? 2 : 1, fixture.FiksIOClientFactoryMock.Invocations.Count);
        current.Verify(
            x => x.NewSubscriptionAsync(It.IsAny<Func<MottattMeldingArgs, Task>>(), null),
            subscribed ? Times.Once : Times.Never
        );
        current.Verify(x => x.DisposeAsync(), Times.Never);
    }

    [Fact]
    public async Task Send_UsesTheOpenClientWhileAReplacementIsBeingCreated()
    {
        await using var fixture = TestFixture.Create(services => services.AddFiksIOClient());
        var (request, response) = MessageRequestAndResponseFactory();
        var current = new Mock<KS.Fiks.IO.Client.IFiksIOClient>();
        current.Setup(x => x.IsOpenAsync()).ReturnsAsync(true);
        current
            .Setup(x => x.Send(It.IsAny<MeldingRequest>(), It.IsAny<IList<IPayload>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(response);
        var creating = new TaskCompletionSource<KS.Fiks.IO.Client.IFiksIOClient>(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        fixture
            .FiksIOClientFactoryMock.SetupSequence(x =>
                x.CreateClient(It.IsAny<ExternalFiksIOConfiguration>(), It.IsAny<IAmqpWatcher>())
            )
            .ReturnsAsync(current.Object)
            .Returns(creating.Task);
        await fixture.FiksIOClient.InitializeFiksIOClient();

        var replacing = fixture.FiksIOClient.Reconnect();
        try
        {
            var result = await fixture.FiksIOClient.SendMessage(request).WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Equal(response.MeldingId, result.MessageId);
        }
        finally
        {
            creating.SetResult(Mock.Of<KS.Fiks.IO.Client.IFiksIOClient>());
            await replacing;
        }
    }

    [Fact]
    public async Task ChildTask_SendsNormallyOnceTheListenerReturns()
    {
        var time = new FakeTimeProvider();
        await using var fixture = TestFixture.Create(services =>
        {
            services.AddFiksIOClient();
            services.AddSingleton<TimeProvider>(time);
        });
        var client = new Mock<KS.Fiks.IO.Client.IFiksIOClient>();
        client.Setup(x => x.IsOpenAsync()).ReturnsAsync(true);
        var (request, response) = MessageRequestAndResponseFactory();
        client
            .Setup(x => x.Send(It.IsAny<MeldingRequest>(), It.IsAny<IList<IPayload>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(response);
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<FiksIOMessageResponse>? child = null;
        var deliver = await Subscribe(
            fixture,
            _ =>
            {
                child = Task.Run(async () =>
                {
                    await start.Task;
                    return await fixture.FiksIOClient.SendMessage(request);
                });
                throw new IOException();
            },
            client: client
        );

        await deliver();
        start.SetResult();
        await child!.WaitAsync(TimeSpan.FromSeconds(5));

        client.Verify(x => x.IsOpenAsync(), Times.Once);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Listener_CanSendWhenItsAmqpConnectionIsClosed(bool disposing)
    {
        await using var fixture = TestFixture.Create(services => services.AddFiksIOClient());
        var (request, response) = MessageRequestAndResponseFactory();
        var client = new Mock<KS.Fiks.IO.Client.IFiksIOClient>();
        var account = Guid.NewGuid();
        client.SetupGet(x => x.KontoId).Returns(account);
        client.Setup(x => x.IsOpenAsync()).ReturnsAsync(false);
        client
            .Setup(x => x.Send(It.IsAny<MeldingRequest>(), It.IsAny<IList<IPayload>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(response);
        var send = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sent = new TaskCompletionSource<Guid>(TaskCreationOptions.RunContinuationsAsynchronously);
        var deliver = await Subscribe(
            fixture,
            async _ =>
            {
                await send.Task;
                var result = await fixture.FiksIOClient.SendMessage(request).WaitAsync(TimeSpan.FromSeconds(5));
                sent.SetResult(result.MessageId);
            },
            client: client
        );

        await deliver();
        var stopping = disposing ? fixture.FiksIOClient.DisposeAsync().AsTask() : Task.CompletedTask;
        send.SetResult();

        Assert.Equal(response.MeldingId, await sent.Task.WaitAsync(TimeSpan.FromSeconds(6)));
        client.Verify(
            x =>
                x.Send(
                    It.Is<MeldingRequest>(m => m.AvsenderKontoId == account),
                    It.IsAny<IList<IPayload>>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
        await stopping.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Single(fixture.FiksIOClientFactoryMock.Invocations);
    }

    [Fact]
    public async Task SendMessage_WhenSendFails_MakesOneAttemptAndThrowsWithLogging()
    {
        // One attempt per call: retries belong to the caller — the workflow engine's step ladder for the
        // Fiks Arkiv task, or whatever policy a standalone consumer wraps the client in.
        var externalFiksIOClientMock = new Mock<KS.Fiks.IO.Client.IFiksIOClient>();
        var loggerMock = new Mock<ILogger<FiksIOClient>>();
        var fixture = TestFixture.Create(services =>
        {
            services.AddFiksIOClient();
            services.AddSingleton(loggerMock.Object);
        });

        var (request, _) = MessageRequestAndResponseFactory();
        var expectedException = new InvalidOperationException("Test send failure");

        fixture
            .FiksIOClientFactoryMock.Setup(x =>
                x.CreateClient(It.IsAny<ExternalFiksIOConfiguration>(), It.IsAny<IAmqpWatcher>())
            )
            .ReturnsAsync(externalFiksIOClientMock.Object);

        externalFiksIOClientMock.Setup(x => x.IsOpenAsync()).ReturnsAsync(true);
        externalFiksIOClientMock
            .Setup(x => x.Send(It.IsAny<MeldingRequest>(), It.IsAny<IList<IPayload>>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(expectedException)
            .Verifiable(Times.Once);

        // Act
        var thrownException = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            fixture.FiksIOClient.SendMessage(request)
        );

        // Assert
        Assert.Same(expectedException, thrownException);
        externalFiksIOClientMock.Verify();
        loggerMock.Verify(
            TestHelpers.MatchLogEntry(
                LogLevel.Error,
                $"Failed to send message {request.MessageType}:{request.SendersReference}",
                loggerMock.Object
            ),
            Times.Once
        );
    }

    [Fact]
    public async Task UpdatedSettingsObject_TriggersReinitializationOfFiksIOClient()
    {
        // Arrange
        Action<FiksIOSettings, string?>? capturedCallback = null;
        var optionsMock = new Mock<IOptionsMonitor<FiksIOSettings>>();
        var externalFiksIOClientMock1 = new Mock<KS.Fiks.IO.Client.IFiksIOClient>();
        var externalFiksIOClientMock2 = new Mock<KS.Fiks.IO.Client.IFiksIOClient>();
        var fixture = TestFixture.Create(
            services =>
            {
                services.AddFiksIOClient();
                services.AddSingleton(optionsMock.Object);
            },
            useDefaultFiksIOSettings: false
        );

        fixture
            .FiksIOClientFactoryMock.SetupSequence(x =>
                x.CreateClient(It.IsAny<ExternalFiksIOConfiguration>(), It.IsAny<IAmqpWatcher>())
            )
            .ReturnsAsync(externalFiksIOClientMock1.Object)
            .ReturnsAsync(externalFiksIOClientMock2.Object);
        externalFiksIOClientMock1.Setup(x => x.DisposeAsync()).Verifiable(Times.Once);
        externalFiksIOClientMock2.Setup(x => x.DisposeAsync()).Verifiable(Times.Never);
        optionsMock.Setup(x => x.CurrentValue).Returns(() => TestHelpers.DefaultFiksIOSettings);
        optionsMock
            .Setup(x => x.OnChange(It.IsAny<Action<FiksIOSettings, string?>>()))
            .Callback(
                (Action<FiksIOSettings, string?> callback) =>
                {
                    capturedCallback = callback;
                }
            );

        // Act
        await fixture.FiksIOClient.InitializeFiksIOClient(); // triggers first creation
        capturedCallback?.Invoke(TestHelpers.DefaultFiksIOSettings, null!);

        // Assert
        fixture.FiksIOClientFactoryMock.Verify();
        externalFiksIOClientMock1.Verify();
        externalFiksIOClientMock2.Verify();
        fixture.AppMetadataMock.VerifyGet(x => x.ApplicationMetadata, Times.Exactly(2));
        Assert.Same(externalFiksIOClientMock2.Object, fixture.FiksIOClient.GetUnderlyingFiksIOClient());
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
    public async Task ListenerFailure_DuringBackoff_ChannelLossOrPauseSkipsRequeue(bool pause)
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

        if (pause)
            await fixture.FiksIOClient.PauseSubscription().WaitAsync(TimeSpan.FromSeconds(5));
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

    [Fact]
    public async Task PausedSubscription_KeepsAReplacementWaitingForAHeldReplyFromSubscribing()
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
        await fixture.FiksIOClient.OnMessageReceived(async _ => await finish.Task);
        var handler = Assert.IsType<Func<MottattMeldingArgs, Task>>(first.Invocations.Single().Arguments[0]);
        var delivery = handler(new MottattMeldingArgs(Mock.Of<IMottattMelding>(), Mock.Of<ISvarSender>()));

        var reconnect = fixture.FiksIOClient.Reconnect();
        var pause = fixture.FiksIOClient.PauseSubscription();
        finish.SetResult();

        await Task.WhenAll(delivery, reconnect, pause).WaitAsync(TimeSpan.FromSeconds(10));
        replacement.Verify(
            x =>
                x.NewSubscriptionAsync(
                    It.IsAny<Func<MottattMeldingArgs, Task>>(),
                    It.IsAny<Func<ConsumerEventArgs, Task>>()
                ),
            Times.Never
        );
        replacement.Verify(x => x.DisposeAsync(), Times.Once);
    }

    [Fact]
    public async Task SendMessage_ThatReconnectsWhileAReplyIsHeld_StopsWaitingWhenCancelled()
    {
        await using var fixture = TestFixture.Create(services => services.AddFiksIOClient());
        var first = new Mock<KS.Fiks.IO.Client.IFiksIOClient>();
        first.Setup(x => x.IsOpenAsync()).ReturnsAsync(false);
        fixture
            .FiksIOClientFactoryMock.SetupSequence(x =>
                x.CreateClient(It.IsAny<ExternalFiksIOConfiguration>(), It.IsAny<IAmqpWatcher>())
            )
            .ReturnsAsync(first.Object)
            .ReturnsAsync(Mock.Of<KS.Fiks.IO.Client.IFiksIOClient>());
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await fixture.FiksIOClient.OnMessageReceived(async _ => await finish.Task);
        var handler = Assert.IsType<Func<MottattMeldingArgs, Task>>(
            first
                .Invocations.Single(i => i.Method.Name == nameof(KS.Fiks.IO.Client.IFiksIOClient.NewSubscriptionAsync))
                .Arguments[0]
        );
        var delivery = handler(new MottattMeldingArgs(Mock.Of<IMottattMelding>(), Mock.Of<ISvarSender>()));
        var (request, _) = MessageRequestAndResponseFactory();
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));
        try
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                fixture.FiksIOClient.SendMessage(request, cancellation.Token).WaitAsync(TimeSpan.FromSeconds(5))
            );
        }
        finally
        {
            finish.SetResult();
        }

        await delivery.WaitAsync(TimeSpan.FromSeconds(10));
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

    private static (FiksIOMessageRequest, SendtMelding) MessageRequestAndResponseFactory()
    {
        var request = new FiksIOMessageRequest(
            Recipient: Guid.NewGuid(),
            MessageType: "test.message.type",
            SendersReference: Guid.NewGuid(),
            CorrelationId: "correlation-id-123",
            Payload: []
        );

        var expectedExternalResult = SendtMelding.FromSentMessageApiModel(
            new SendtMeldingApiModel
            {
                MeldingId = Guid.NewGuid(),
                MeldingType = request.MessageType,
                AvsenderKontoId = Guid.NewGuid(),
                MottakerKontoId = request.Recipient,
            }
        );

        return (request, expectedExternalResult);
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
