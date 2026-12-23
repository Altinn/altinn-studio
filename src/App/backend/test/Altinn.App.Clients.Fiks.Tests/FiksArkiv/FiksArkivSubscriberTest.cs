using System.Text.Json;
using Altinn.App.Clients.Fiks.Extensions;
using Altinn.App.Clients.Fiks.FiksArkiv;
using Altinn.App.Clients.Fiks.FiksArkiv.Models;
using Altinn.App.Clients.Fiks.FiksIO;
using Altinn.App.Clients.Fiks.FiksIO.Models;
using Altinn.App.Core.Features.Process;
using KS.Fiks.Arkiv.Models.V1.Meldingstyper;
using KS.Fiks.IO.Client.Models;
using KS.Fiks.IO.Client.Send;
using KS.Fiks.IO.Crypto.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Moq;
using MessageReceivedCallback = System.Func<
    Altinn.App.Clients.Fiks.FiksIO.Models.FiksIOReceivedMessage,
    System.Threading.Tasks.Task
>;

namespace Altinn.App.Clients.Fiks.Tests.FiksArkiv;

public class FiksArkivSubscriberTest
{
    [Fact]
    public async Task ExecuteAsync_StopsWhenCancellationRequested()
    {
        // Arrange
        var messageListenerRegistered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fiksIOClientMock = new Mock<IFiksIOClient>();
        var loggerMock = new Mock<ILogger<FiksArkivSubscriber>>();
        fiksIOClientMock
            .Setup(x => x.OnMessageReceived(It.IsAny<MessageReceivedCallback>()))
            .Returns(() =>
            {
                messageListenerRegistered.TrySetResult();
                return Task.CompletedTask;
            });
        fiksIOClientMock.Setup(x => x.DisposeAsync()).Returns(ValueTask.CompletedTask);

        await using var fixture = TestFixture.Create(services =>
        {
            services.AddFiksArkiv();
            services.AddSingleton(fiksIOClientMock.Object);
            services.AddSingleton(loggerMock.Object);
        });

        // Act
        await fixture.FiksArkivSubscriber.StartAsync(CancellationToken.None);
        await messageListenerRegistered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await fixture.FiksArkivSubscriber.StopAsync(CancellationToken.None);

        // Assert
        fiksIOClientMock.Verify(x => x.OnMessageReceived(It.IsAny<MessageReceivedCallback>()), Times.Once);
        fiksIOClientMock.Verify(x => x.DisposeAsync(), Times.Once);
        loggerMock.Verify(
            TestHelpers.MatchLogEntry(LogLevel.Information, "Fiks Arkiv Service stopping.", loggerMock.Object),
            Times.Once
        );
    }

    [Fact]
    public async Task ExecuteAsync_PerformsHealthCheck_ReconnectsWhenRequired()
    {
        // Arrange
        var messageListenerRegistered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reconnectCalled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fiksIOClientMock = new Mock<IFiksIOClient>();
        var loggerMock = new Mock<ILogger<FiksArkivSubscriber>>();
        var fakeTime = new FakeTimeProvider();
        fiksIOClientMock
            .Setup(x => x.OnMessageReceived(It.IsAny<MessageReceivedCallback>()))
            .Returns(() =>
            {
                messageListenerRegistered.TrySetResult();
                return Task.CompletedTask;
            });
        fiksIOClientMock.Setup(x => x.IsHealthy()).ReturnsAsync(false);
        fiksIOClientMock
            .Setup(x => x.Reconnect())
            .Returns(() =>
            {
                reconnectCalled.TrySetResult();
                return Task.CompletedTask;
            });
        fiksIOClientMock.Setup(x => x.DisposeAsync()).Returns(ValueTask.CompletedTask);

        await using var fixture = TestFixture.Create(services =>
        {
            services.AddFiksArkiv();
            services.AddSingleton(fiksIOClientMock.Object);
            services.AddSingleton(loggerMock.Object);
            services.AddSingleton<TimeProvider>(fakeTime);
        });

        // Act
        await fixture.FiksArkivSubscriber.StartAsync(CancellationToken.None);
        await messageListenerRegistered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await AdvanceTimeUntil(fakeTime, reconnectCalled.Task, TimeSpan.FromSeconds(16));

        // Assert
        fiksIOClientMock.Verify(x => x.IsHealthy(), Times.Once);
        fiksIOClientMock.Verify(x => x.Reconnect(), Times.Once);
        loggerMock.Verify(
            TestHelpers.MatchLogEntry(LogLevel.Warning, "FiksIO Client is unhealthy, reconnecting.", loggerMock.Object),
            Times.Once
        );
    }

    [Theory]
    [InlineData(FiksArkivMeldingtype.Ugyldigforespørsel)]
    [InlineData(FiksArkivMeldingtype.Serverfeil)]
    [InlineData(FiksArkivMeldingtype.Ikkefunnet)]
    [InlineData(FiksArkivMeldingtype.ArkivmeldingOpprettMottatt)]
    [InlineData(FiksArkivMeldingtype.ArkivmeldingOpprettKvittering)]
    public async Task ExecuteAsync_RegistersMessageReceivedHandler_ForwardsEveryMessageToTheReplyAddress(
        string messageType
    )
    {
        // The subscriber classifies nothing: what a message means is the waiting task's business.
        var fiksIOClientMock = new Mock<IFiksIOClient>();
        var forwarder = RecordingForwarder(out var forwarded);
        var messageId = Guid.NewGuid();
        var replyAddressId = Guid.Parse("c0ffee11-1111-4a1a-9c3d-4d5e6f708192");
        var svarSenderMock = new Mock<ISvarSender>();
        FiksIOReceivedMessage message = ReceivedMessage(
            messageType,
            messageId,
            replyAddressId.ToString().ToUrlSafeBase64(),
            svarSenderMock
        );
        MessageReceivedCallback? messageReceivedCallback = null;

        await using var fixture = TestFixture.Create(services =>
        {
            services.AddFiksArkiv();
            services.AddSingleton(fiksIOClientMock.Object);
            services.AddSingleton(forwarder.Object);
        });

        fiksIOClientMock
            .Setup(x => x.OnMessageReceived(It.IsAny<MessageReceivedCallback>()))
            .Returns(
                (MessageReceivedCallback callback) =>
                {
                    messageReceivedCallback = callback;
                    return Task.CompletedTask;
                }
            )
            .Verifiable(Times.Once);

        await fixture.FiksArkivSubscriber.StartAsync(CancellationToken.None);
        await WaitUntil(() => messageReceivedCallback is not null);
        await messageReceivedCallback!.Invoke(message);

        var delivery = Assert.Single(forwarded);
        Assert.Equal(replyAddressId, delivery.ReplyAddressId);
        Assert.Equal(fixture.FiksArkivServiceTask.Type, delivery.ServiceTaskType);
        Assert.Equal(messageId.ToString(), delivery.IdempotencyKey);
        var stored = JsonSerializer.Deserialize<StoredFiksArkivMessage>(delivery.Payload);
        Assert.NotNull(stored);
        Assert.Equal(messageType, stored.MessageType);
        Assert.Equal(messageId, stored.MessageId);
        Assert.Equal("dummy.txt", Assert.Single(stored.Payloads!).Filename);

        fiksIOClientMock.Verify();
        svarSenderMock.Verify(x => x.AckAsync(), Times.Once);
        svarSenderMock.VerifyNoOtherCalls();
    }

    [Theory]
    // Not decodable at all — what another integration sharing this Fiks IO account routinely produces.
    [InlineData("@@@")]
    // Decodable, but not an address.
    [InlineData("bm90LWEtZ3VpZA")]
    // An address that addresses nothing.
    [InlineData("MDAwMDAwMDAtMDAwMC0wMDAwLTAwMDAtMDAwMDAwMDAwMDAw")]
    public async Task IncomingMessageListener_WithoutAUsableReplyAddress_AcknowledgesWithoutForwarding(
        string rawCorrelationId
    )
    {
        var forwarder = RecordingForwarder(out var forwarded);
        var loggerMock = new Mock<ILogger<FiksArkivSubscriber>>();
        var svarSenderMock = new Mock<ISvarSender>();
        FiksIOReceivedMessage message = ReceivedMessage(
            FiksArkivMeldingtype.ArkivmeldingOpprettKvittering,
            Guid.NewGuid(),
            rawCorrelationId,
            svarSenderMock
        );

        await using var fixture = TestFixture.Create(services =>
        {
            services.AddFiksArkiv();
            services.AddSingleton(loggerMock.Object);
            services.AddSingleton(forwarder.Object);
        });

        await fixture.FiksArkivSubscriber.IncomingMessageListener(message);

        Assert.Empty(forwarded);
        svarSenderMock.Verify(x => x.AckAsync(), Times.Once);
        svarSenderMock.Verify(x => x.RejectWithRequeueAsync(), Times.Never);
        loggerMock.Verify(
            TestHelpers.MatchLogEntry(LogLevel.Error, "no usable correlation ID", loggerMock.Object),
            Times.Once
        );
    }

    [Theory]
    [InlineData(ServiceTaskReplyForwardOutcome.EngineUnavailable, 2)]
    [InlineData(ServiceTaskReplyForwardOutcome.SigningUnavailable, 2)]
    [InlineData(ServiceTaskReplyForwardOutcome.Unroutable, 1)]
    [InlineData(ServiceTaskReplyForwardOutcome.Late, 1)]
    [InlineData(ServiceTaskReplyForwardOutcome.PayloadTooLarge, 1)]
    [InlineData(ServiceTaskReplyForwardOutcome.TooManyReplies, 1)]
    [InlineData(ServiceTaskReplyForwardOutcome.Rejected, 1)]
    public async Task IncomingMessageListener_RetriesOnlyTransientOutcomes(
        ServiceTaskReplyForwardOutcome outcome,
        int expectedCalls
    )
    {
        var fakeTime = new FakeTimeProvider();
        var forwarder = new Mock<IServiceTaskReplyForwarder>(MockBehavior.Strict);
        forwarder
            .SetupSequence(x =>
                x.ForwardReply(
                    It.IsAny<Guid>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ThrowsAsync(new ServiceTaskReplyForwardException(outcome, _replyAddressId, "key", outcome.ToString()))
            .Returns(Task.CompletedTask);
        var svarSenderMock = new Mock<ISvarSender>();
        FiksIOReceivedMessage message = ReceivedMessage(
            FiksArkivMeldingtype.ArkivmeldingOpprettKvittering,
            Guid.NewGuid(),
            _replyAddressId.ToString().ToUrlSafeBase64(),
            svarSenderMock
        );

        await using var fixture = TestFixture.Create(services =>
        {
            services.AddFiksArkiv();
            services.AddSingleton(forwarder.Object);
            services.AddSingleton<TimeProvider>(fakeTime);
        });

        Task listening = fixture.FiksArkivSubscriber.IncomingMessageListener(message);
        fakeTime.Advance(TimeSpan.FromSeconds(1));
        await listening.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(expectedCalls, forwarder.Invocations.Count);
        svarSenderMock.Verify(x => x.AckAsync(), Times.Once);
        svarSenderMock.Verify(x => x.RejectWithRequeueAsync(), Times.Never);
    }

    [Theory]
    [InlineData("Development")]
    [InlineData("Staging")]
    [InlineData("Unknown")]
    public async Task IncomingMessageListener_OutsideProduction_AcknowledgesAMessageThatFailsUnexpectedly(
        string environment
    )
    {
        // Resolving the unregistered forwarder throws something that is not a forwarding verdict, after the
        // message has been read and logged.
        var loggerMock = new Mock<ILogger<FiksArkivSubscriber>>();
        var svarSenderMock = new Mock<ISvarSender>();
        FiksIOReceivedMessage message = ReceivedMessage(
            FiksArkivMeldingtype.ArkivmeldingOpprettKvittering,
            Guid.NewGuid(),
            _replyAddressId.ToString().ToUrlSafeBase64(),
            svarSenderMock
        );

        await using var fixture = TestFixture.Create(
            services =>
            {
                services.AddFiksArkiv();
                services.AddSingleton(loggerMock.Object);
            },
            hostEnvironment: environment
        );

        await fixture.FiksArkivSubscriber.IncomingMessageListener(message).WaitAsync(TimeSpan.FromSeconds(5));

        svarSenderMock.Verify(x => x.AckAsync(), Times.Once);
        svarSenderMock.Verify(x => x.RejectWithRequeueAsync(), Times.Never);
        loggerMock.Verify(
            TestHelpers.MatchLogEntry(LogLevel.Error, "failed with unrecoverable error", loggerMock.Object),
            Times.Once
        );
    }

    [Fact]
    public async Task IncomingMessageListener_InProduction_PropagatesAnUnreadableEnvelopeWithoutAcknowledging()
    {
        var envelope = new Mock<IMottattMelding>();
        envelope.Setup(x => x.MeldingType).Throws(new FormatException());
        var responder = new Mock<ISvarSender>();
        var message = new FiksIOReceivedMessage(new MottattMeldingArgs(envelope.Object, responder.Object));
        await using var fixture = TestFixture.Create(
            services => services.AddFiksArkiv(),
            hostEnvironment: "Production"
        );

        await Assert.ThrowsAsync<FormatException>(() => fixture.FiksArkivSubscriber.IncomingMessageListener(message));

        responder.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task IncomingMessageListener_InProduction_RetriesAFailedDownloadWithoutATimeLimit()
    {
        var fakeTime = new FakeTimeProvider();
        var forwarder = RecordingForwarder(out var forwarded);
        var svarSenderMock = new Mock<ISvarSender>();
        var mottattMeldingMock = new Mock<IMottattMelding>();
        mottattMeldingMock.Setup(x => x.MeldingType).Returns(FiksArkivMeldingtype.ArkivmeldingOpprettKvittering);
        mottattMeldingMock.Setup(x => x.MeldingId).Returns(Guid.NewGuid());
        mottattMeldingMock.Setup(x => x.KlientKorrelasjonsId).Returns(_replyAddressId.ToString().ToUrlSafeBase64());
        mottattMeldingMock.Setup(x => x.HasPayload).Returns(true);
        mottattMeldingMock
            .SetupSequence(x => x.DecryptedPayloads)
            .ThrowsAsync(new IOException("Dokumentlager download failed"))
            .ReturnsAsync([new StreamPayload(Stream.Null, "dummy.txt")]);
        var message = new FiksIOReceivedMessage(
            new MottattMeldingArgs(mottattMeldingMock.Object, svarSenderMock.Object)
        );

        await using var fixture = TestFixture.Create(
            services =>
            {
                services.AddFiksArkiv();
                services.AddSingleton(forwarder.Object);
                services.AddSingleton<TimeProvider>(fakeTime);
            },
            hostEnvironment: "Production"
        );

        Task listening = fixture.FiksArkivSubscriber.IncomingMessageListener(message);
        fakeTime.Advance(TimeSpan.FromDays(1));
        await listening.WaitAsync(TimeSpan.FromSeconds(5));

        mottattMeldingMock.VerifyGet(x => x.DecryptedPayloads, Times.Exactly(2));
        Assert.Single(forwarded);
        svarSenderMock.Verify(x => x.AckAsync(), Times.Once);
        svarSenderMock.VerifyNoOtherCalls();
    }

    private static readonly Guid _replyAddressId = Guid.Parse("c0ffee11-1111-4a1a-9c3d-4d5e6f708192");

    private static Mock<IServiceTaskReplyForwarder> RecordingForwarder(
        out List<(Guid ReplyAddressId, string ServiceTaskType, string Payload, string IdempotencyKey)> forwarded
    )
    {
        var recorded = new List<(Guid, string, string, string)>();
        forwarded = recorded!;
        var forwarder = new Mock<IServiceTaskReplyForwarder>(MockBehavior.Strict);
        forwarder
            .Setup(x =>
                x.ForwardReply(
                    It.IsAny<Guid>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback(
                (
                    Guid replyAddressId,
                    string serviceTaskType,
                    string payload,
                    string idempotencyKey,
                    CancellationToken _
                ) => recorded.Add((replyAddressId, serviceTaskType, payload, idempotencyKey))
            )
            .Returns(Task.CompletedTask);
        return forwarder;
    }

    private static FiksIOReceivedMessage ReceivedMessage(
        string messageType,
        Guid messageId,
        string rawCorrelationId,
        Mock<ISvarSender> svarSenderMock
    )
    {
        var mottattMeldingMock = new Mock<IMottattMelding>();
        mottattMeldingMock.Setup(x => x.MeldingType).Returns(messageType);
        mottattMeldingMock.Setup(x => x.MeldingId).Returns(messageId);
        mottattMeldingMock.Setup(x => x.KlientKorrelasjonsId).Returns(rawCorrelationId);
        mottattMeldingMock.Setup(x => x.HasPayload).Returns(true);
        mottattMeldingMock.Setup(x => x.DecryptedPayloads).ReturnsAsync([new StreamPayload(Stream.Null, "dummy.txt")]);
        return new FiksIOReceivedMessage(new MottattMeldingArgs(mottattMeldingMock.Object, svarSenderMock.Object));
    }

    private static async Task WaitUntil(Func<bool> condition, TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(5));

        while (!condition())
        {
            if (DateTime.UtcNow >= deadline)
                throw new TimeoutException("Timed out waiting for the background service to reach the expected state.");

            await Task.Delay(10);
        }
    }

    private static async Task AdvanceTimeUntil(FakeTimeProvider timeProvider, Task signal, TimeSpan maximumAdvance)
    {
        var step = TimeSpan.FromSeconds(1);
        var remaining = maximumAdvance;

        while (!signal.IsCompleted && remaining > TimeSpan.Zero)
        {
            var currentStep = remaining > step ? step : remaining;
            timeProvider.Advance(currentStep);
            remaining -= currentStep;
            await Task.WhenAny(signal, Task.Delay(2));
        }

        await signal.WaitAsync(TimeSpan.FromSeconds(5));
    }
}
