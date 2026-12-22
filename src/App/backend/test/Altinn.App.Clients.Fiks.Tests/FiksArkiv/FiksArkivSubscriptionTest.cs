using System.Diagnostics;
using System.Threading.Channels;
using Altinn.App.Clients.Fiks.Extensions;
using Altinn.App.Clients.Fiks.FiksArkiv;
using Altinn.App.Clients.Fiks.FiksIO;
using Altinn.App.Clients.Fiks.FiksIO.Models;
using Altinn.App.Core.Features;
using Altinn.App.Core.Features.Process;
using Altinn.App.Core.Models;
using KS.Fiks.IO.Client.Amqp;
using KS.Fiks.IO.Client.Configuration;
using KS.Fiks.IO.Client.Models;
using KS.Fiks.IO.Client.Send;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Moq;
using RabbitMQ.Client.Events;
using ExternalClient = KS.Fiks.IO.Client.IFiksIOClient;
using ShutdownInitiator = RabbitMQ.Client.ShutdownInitiator;

namespace Altinn.App.Clients.Fiks.Tests.FiksArkiv;

public class FiksArkivSubscriptionTest : IAsyncLifetime
{
    private readonly Guid _messageId = Guid.NewGuid();
    private readonly Guid _address = Guid.NewGuid();
    private readonly SubscriptionClock _time = new();
    private readonly Mock<IServiceTaskReplyForwarder> _forwarder = new();
    private readonly Mock<ISvarSender> _responder = new();
    private readonly Mock<ExternalClient> _client = new();
    private readonly Mock<ILogger<FiksArkivSubscriber>> _logger = new();
    private readonly TestFixture _fixture;
    private readonly List<Func<MottattMeldingArgs, Task>> _subscriptions = [];
    private bool _failSubscription;
    private bool _failCreation;
    private FiksArkivSubscriber Subscriber => _fixture.FiksArkivSubscriber;

    public FiksArkivSubscriptionTest()
    {
        _fixture = TestFixture.Create(services =>
        {
            services.AddFiksArkiv();
            services.AddSingleton<TimeProvider>(_time);
            services.AddSingleton(_ => new Telemetry(new AppIdentifier("ttd", "test")));
            services.AddSingleton(_forwarder.Object);
            services.AddSingleton(_logger.Object);
        });
        // Generating the signing key can take longer than the timeout for the first subscription tick.
        _ = _fixture.FiksIOClient.AsiceCertificate;
        _fixture
            .FiksIOClientFactoryMock.Setup(x =>
                x.CreateClient(It.IsAny<FiksIOConfiguration>(), It.IsAny<IAmqpWatcher>())
            )
            .ReturnsAsync(() => _failCreation ? throw new IOException() : _client.Object);
        _client.Setup(x => x.IsOpenAsync()).ReturnsAsync(true);
        _client
            .Setup(x => x.NewSubscriptionAsync(It.IsAny<Func<MottattMeldingArgs, Task>>(), null))
            .Callback(
                (Func<MottattMeldingArgs, Task> handler, Func<ConsumerEventArgs, Task>? _) =>
                {
                    if (_failSubscription)
                        throw new IOException();
                    _subscriptions.Add(handler);
                }
            );
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await Subscriber.StopAsync(deadline.Token);
        await _fixture.DisposeAsync();
    }

    [Fact]
    public async Task Startup_SubscribesWithoutProbingTheWorkflowEngine()
    {
        await Subscriber.StartAsync(CancellationToken.None);
        await _time.ExpectDelay(15);

        Assert.Single(_subscriptions);
        _fixture.HttpClientFactoryMock.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Startup_RetriesBothConnectionAndSubscriptionFailuresWithBackoff()
    {
        _failCreation = true;
        await Subscriber.StartAsync(CancellationToken.None);
        await _time.ExpectDelay(5);
        _failCreation = false;
        _failSubscription = true;
        _time.Advance(TimeSpan.FromSeconds(5));
        await _time.ExpectDelay(10);
        _failSubscription = false;
        _time.Advance(TimeSpan.FromSeconds(10));
        await _time.ExpectDelay(15);

        Assert.Single(_subscriptions);
    }

    [Fact]
    public async Task Monitor_DoesNotReplaceAConnectionRestoredDuringTheHealthCheck()
    {
        await Subscriber.StartAsync(CancellationToken.None);
        await _time.ExpectDelay(15);
        var checking = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var health = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _client.Setup(x => x.IsOpenAsync()).Callback(() => checking.TrySetResult()).Returns(health.Task);

        _time.Advance(TimeSpan.FromSeconds(15));
        try
        {
            await checking.Task.WaitAsync(TimeSpan.FromSeconds(5));
            _client.Setup(x => x.IsOpenAsync()).ReturnsAsync(true);
            await _fixture.FiksIOClient.Reconnect();
        }
        finally
        {
            health.SetResult(false);
        }

        await _time.ExpectDelay(15);
        Assert.Equal(2, _subscriptions.Count);
    }

    [Fact]
    public async Task Monitor_RetriesChangedSettingsUntilItCanReplaceTheOpenSubscription()
    {
        await Subscriber.StartAsync(CancellationToken.None);
        await _time.ExpectDelay(15);
        _fixture.ReloadFiksIOSettings(TestHelpers.DefaultFiksIOSettings);
        _time.Advance(TimeSpan.FromSeconds(15));
        await _time.ExpectDelay(15);

        _failCreation = true;
        _fixture.ReloadFiksIOSettings(TestHelpers.DefaultFiksIOSettings with { IntegrationPassword = "rotated" });
        Assert.Single(_fixture.FiksIOClientFactoryMock.Invocations);

        _time.Advance(TimeSpan.FromSeconds(15));
        await _time.ExpectDelay(5);
        _client.Verify(x => x.DisposeAsync(), Times.Never);

        _failCreation = false;
        _time.Advance(TimeSpan.FromSeconds(5));
        await _time.ExpectDelay(15);
        Assert.Equal(2, _subscriptions.Count);
        var configuration = Assert.IsType<FiksIOConfiguration>(
            _fixture.FiksIOClientFactoryMock.Invocations[^1].Arguments[0]
        );
        Assert.Equal("rotated", configuration.IntegrasjonConfiguration.IntegrasjonPassord);
        Assert.True(await _fixture.FiksIOClient.IsHealthy());
    }

    [Fact]
    public async Task Monitor_FailedReconnectRetriesAfterBackoff()
    {
        await Subscriber.StartAsync(CancellationToken.None);
        await _time.ExpectDelay(15);
        _client.Setup(x => x.IsOpenAsync()).ReturnsAsync(false);
        _failCreation = true;
        _time.Advance(TimeSpan.FromSeconds(15));
        await _time.ExpectDelay(5);
        VerifyLog(LogLevel.Error, "Failed to reconnect", Times.Once());
        _time.Advance(TimeSpan.FromSeconds(5));
        await _time.ExpectDelay(10);
        _failCreation = false;
        _time.Advance(TimeSpan.FromSeconds(10));
        await _time.ExpectDelay(15);
        Assert.Equal(2, _subscriptions.Count);
    }

    [Theory]
    [InlineData(ServiceTaskReplyForwardOutcome.EngineUnavailable)]
    [InlineData(ServiceTaskReplyForwardOutcome.SigningUnavailable)]
    [InlineData(null)]
    public async Task InProduction_LogsErrorsImmediatelyAndEveryTenMinutesUntilRecovery(
        ServiceTaskReplyForwardOutcome? outcome
    )
    {
        _fixture.HostEnvironmentMock.Setup(x => x.EnvironmentName).Returns("Production");
        string reason = outcome is null ? "System.IO.IOException" : Telemetry.Fiks.ErrorType(outcome.Value);
        await StartDelivery(outcome);
        await _time.ExpectDelay(1);
        VerifyLog(
            LogLevel.Error,
            $"Could not forward Fiks Arkiv message {_messageId} to reply address {_address}",
            Times.Once()
        );
        _time.Advance(TimeSpan.FromSeconds(1));
        foreach (int seconds in new[] { 2, 4, 8, 16 })
            await _time.AdvanceDelay(seconds);
        await _time.ExpectDelay(30);
        _time.Advance(TimeSpan.FromMinutes(9.5) - TimeSpan.FromSeconds(31));
        await _time.ExpectDelay(30);
        VerifyLog(LogLevel.Error, reason, Times.Once());
        VerifyLog(LogLevel.Debug, "Retrying in", Times.Exactly(6));

        _time.Advance(TimeSpan.FromSeconds(30));
        await _time.ExpectDelay(30);
        VerifyLog(LogLevel.Error, $"after 00:10:00 ({reason})", Times.Once());
        _time.Advance(TimeSpan.FromSeconds(30));
        await _time.ExpectDelay(30);
        VerifyLog(LogLevel.Debug, "Retrying in", Times.Exactly(7));
        _time.Advance(TimeSpan.FromMinutes(9.5));
        await _time.ExpectDelay(30);
        VerifyLog(LogLevel.Error, $"after 00:20:00 ({reason})", Times.Once());
        VerifyLog(LogLevel.Error, "Retrying in", Times.Exactly(3));
        Assert.All(
            _logger.Invocations.Where(call =>
                call.Method.Name == nameof(ILogger.Log) && call.Arguments[0] is LogLevel.Error
            ),
            call => Assert.IsAssignableFrom<Exception>(call.Arguments[3])
        );

        _forwarder.Reset();
        _time.Advance(TimeSpan.FromSeconds(30));
        await WaitForDelivery();
        VerifyLog(LogLevel.Information, $"Message {_messageId} forwarded successfully after 00:20:30", Times.Once());
        Assert.Single(_forwarder.Invocations);
        _responder.Verify(x => x.AckAsync(), Times.Once);
        _responder.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(ServiceTaskReplyForwardOutcome.EngineUnavailable)]
    [InlineData(ServiceTaskReplyForwardOutcome.SigningUnavailable)]
    public async Task Outage_InProduction_RetriesUntilTheMailboxClosesAfterADay(ServiceTaskReplyForwardOutcome outcome)
    {
        _fixture.HostEnvironmentMock.Setup(x => x.EnvironmentName).Returns("Production");
        await StartDelivery(outcome);
        await _time.ExpectDelay(1);
        _time.Advance(TimeSpan.FromDays(1));
        await _time.ExpectDelay(2);
        FailForwarding(ServiceTaskReplyForwardOutcome.Late);
        _time.Advance(TimeSpan.FromSeconds(2));
        await WaitForDelivery();

        VerifyLog(
            LogLevel.Error,
            $"Fiks Arkiv message {_messageId} could not be delivered to a waiting service task (late)",
            Times.Once()
        );
        _responder.Verify(x => x.AckAsync(), Times.Once);
        _responder.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ProcessSpan_ReportsTheFinalResultAfterRetries(bool recovered)
    {
        Activity? receive = null;
        using var listener = ListenForReceive(activity => receive = activity);
        await StartDelivery(ServiceTaskReplyForwardOutcome.EngineUnavailable);
        await _time.ExpectDelay(1);
        if (recovered)
            _forwarder.Reset();
        else
            FailForwarding(ServiceTaskReplyForwardOutcome.Rejected);
        _time.Advance(TimeSpan.FromSeconds(1));
        await WaitForDelivery();

        Assert.NotNull(receive);
        Assert.Equal(recovered ? ActivityStatusCode.Unset : ActivityStatusCode.Error, receive.Status);
        Assert.Equal(recovered ? null : "rejected", receive.GetTagItem("error.type"));
    }

    [Fact]
    public async Task ConnectionLostDuringRetry_ReceiveSpanIncludesTheLastFailureBeforeCancellation()
    {
        Activity? receive = null;
        using var listener = ListenForReceive(activity => receive = activity);
        await StartDelivery(ServiceTaskReplyForwardOutcome.EngineUnavailable);
        await _time.AdvanceDelay(1);
        await _time.ExpectDelay(2);
        FailForwarding(ServiceTaskReplyForwardOutcome.SigningUnavailable);
        _time.Advance(TimeSpan.FromSeconds(2));
        await _time.ExpectDelay(4);
        await SignalShutdown(channel: true);
        await WaitForDelivery();

        Assert.NotNull(receive);
        Assert.Equal(ActivityStatusCode.Error, receive.Status);
        Assert.Equal("signing_unavailable", receive.GetTagItem("error.type"));
    }

    private ActivityListener ListenForReceive(Action<Activity> onReceive)
    {
        var telemetry = _fixture.App.Services.GetRequiredService<Telemetry>();
        var listener = new ActivityListener
        {
            ShouldListenTo = source => source == telemetry.LibraryActivitySource,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStarted = activity =>
            {
                if (activity.OperationName == "process")
                    onReceive(activity);
            },
        };
        ActivitySource.AddActivityListener(listener);
        return listener;
    }

    [Fact]
    public async Task FailedAcknowledgement_RecoversTheSubscriptionWithoutAcknowledgingAgain()
    {
        _responder.Setup(x => x.AckAsync()).ThrowsAsync(new IOException());
        await Subscriber.StartAsync(CancellationToken.None);
        await _time.ExpectDelay(15);

        await Deliver(_address);
        await WaitForDelivery();
        Assert.Single(_subscriptions);
        _time.Advance(TimeSpan.FromSeconds(15));
        await _time.ExpectDelay(15);

        _responder.Verify(x => x.AckAsync(), Times.Once);
        _responder.VerifyNoOtherCalls();
        Assert.Equal(2, _subscriptions.Count);
    }

    [Fact]
    public async Task FailedAcknowledgement_StillProcessesTheDeliveryQueuedWhileTheAckWasPending()
    {
        var ack = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _responder.SetupSequence(x => x.AckAsync()).Returns(ack.Task).Returns(Task.CompletedTask);
        await Subscriber.StartAsync(CancellationToken.None);
        await _time.ExpectDelay(15);

        await Deliver(_address);
        await Deliver(Guid.NewGuid());
        ack.SetException(new IOException());
        await WaitForDelivery();

        _responder.Verify(x => x.AckAsync(), Times.Exactly(2));
    }

    [Fact]
    public async Task Dispose_WaitsForTheFinalAcknowledgementBeforeClosingTheConnection()
    {
        await StartDelivery(ServiceTaskReplyForwardOutcome.EngineUnavailable);
        await _time.ExpectDelay(1);
        _forwarder.Reset();
        var ack = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _responder.Setup(x => x.AckAsync()).Returns(ack.Task);
        _time.Advance(TimeSpan.FromSeconds(1));
        var stopping = _fixture.FiksIOClient.DisposeAsync().AsTask();
        try
        {
            _client.Verify(x => x.DisposeAsync(), Times.Never);
            _responder.Verify(x => x.AckAsync(), Times.Once);
        }
        finally
        {
            ack.SetResult();
        }
        await stopping.WaitAsync(TimeSpan.FromSeconds(5));
        _client.Verify(x => x.DisposeAsync(), Times.Once);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ShutdownOfChannelOrConnection_EndsTheHoldAndProcessesTheNextReplyOnTheSameClient(bool channel)
    {
        await StartDelivery(ServiceTaskReplyForwardOutcome.EngineUnavailable);
        await _time.ExpectDelay(1);
        await SignalShutdown(channel);
        await WaitForDelivery();
        _responder.VerifyNoOtherCalls();
        Assert.Single(_forwarder.Invocations);
        VerifyLog(LogLevel.Information, "the channel or connection closed", Times.Once());

        await Deliver(Guid.NewGuid());
        await WaitForDelivery();
        _responder.Verify(x => x.AckAsync(), Times.Once);
    }

    [Fact]
    public async Task ConnectionLostDuringRetry_LetsTheForwardFinishWithoutAcknowledging()
    {
        await StartDelivery(ServiceTaskReplyForwardOutcome.EngineUnavailable);
        var pending = DelayForward();
        await _time.AdvanceDelay(1);
        await SignalShutdown(channel: false);
        pending.SetResult();
        await WaitForDelivery();

        Assert.False(ForwardToken().IsCancellationRequested);
        _responder.VerifyNoOtherCalls();
        VerifyLog(LogLevel.Information, "the channel or connection closed", Times.Once());
    }

    [Theory]
    [InlineData("reconnect")]
    [InlineData("dispose")]
    public async Task RetiringClient_LetsAnInFlightForwardFinishAndAcknowledgesBeforeClosing(string trigger)
    {
        var pending = DelayForward();
        await Subscriber.StartAsync(CancellationToken.None);
        await _time.ExpectDelay(15);
        await Deliver(_address);
        var retiring = RetireClient(trigger);
        try
        {
            _client.Verify(x => x.DisposeAsync(), Times.Never);
        }
        finally
        {
            pending.SetResult();
        }
        await retiring.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.False(ForwardToken().IsCancellationRequested);
        _responder.Verify(x => x.AckAsync(), Times.Once);
        _responder.VerifyNoOtherCalls();
        _client.Verify(x => x.DisposeAsync(), Times.Once);
    }

    [Fact]
    public async Task BrokerCancel_StopsRetriesImmediatelyAndResubscribesOnTheNextHealthCheck()
    {
        await StartDelivery(ServiceTaskReplyForwardOutcome.EngineUnavailable);
        await _time.ExpectDelay(1);
        await Watcher.HandleBasicChannelCancel("consumer");
        await WaitForDelivery();

        Assert.False(await _fixture.FiksIOClient.IsHealthy());
        Assert.Single(_fixture.FiksIOClientFactoryMock.Invocations);
        _responder.VerifyNoOtherCalls();
        _time.Advance(TimeSpan.FromSeconds(15));
        await _time.ExpectDelay(15);

        Assert.Equal(2, _subscriptions.Count);
        Assert.True(await _fixture.FiksIOClient.IsHealthy());
        _forwarder.Reset();
        await Deliver(_address);
        await WaitForDelivery();
        _responder.Verify(x => x.AckAsync(), Times.Once);
    }

    [Fact]
    public async Task Dispose_InterruptsTheRetryWaitAndLeavesTheReplyUnsettled()
    {
        await StartDelivery(ServiceTaskReplyForwardOutcome.EngineUnavailable);
        await _time.ExpectDelay(1);
        await _fixture.FiksIOClient.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));

        _responder.VerifyNoOtherCalls();
        Assert.Single(_forwarder.Invocations);
    }

    [Theory]
    [InlineData("reconnect")]
    [InlineData("dispose")]
    public async Task Retirement_DuringAnInFlightForwardAcknowledgesThePermanentVerdict(string trigger)
    {
        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        FailForwarding(ServiceTaskReplyForwardOutcome.Late, pending.Task);
        await Subscriber.StartAsync(CancellationToken.None);
        await _time.ExpectDelay(15);
        await Deliver(_address);

        var retiring = RetireClient(trigger);
        pending.SetResult();
        await retiring.WaitAsync(TimeSpan.FromSeconds(5));

        _responder.Verify(x => x.AckAsync(), Times.Once);
    }

    [Theory]
    [InlineData(ServiceTaskReplyForwardOutcome.Late)]
    [InlineData(null)]
    public async Task Shutdown_DuringAnInFlightForwardAcknowledgesTheEnginesAnswer(
        ServiceTaskReplyForwardOutcome? outcome
    )
    {
        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (outcome is null)
            pending = DelayForward();
        else
            FailForwarding(outcome, pending.Task);
        await Subscriber.StartAsync(CancellationToken.None);
        await _time.ExpectDelay(15);
        await Deliver(_address);

        var stopping = Subscriber.StopAsync(CancellationToken.None);
        pending.SetResult();
        await stopping.WaitAsync(TimeSpan.FromSeconds(5));

        _responder.Verify(x => x.AckAsync(), Times.Once);
    }

    [Fact]
    public async Task Shutdown_DuringAHeldRetryAcknowledgesAPermanentVerdict()
    {
        await StartDelivery(ServiceTaskReplyForwardOutcome.EngineUnavailable);
        await _time.ExpectDelay(1);
        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        FailForwarding(ServiceTaskReplyForwardOutcome.Late, pending.Task);
        _time.Advance(TimeSpan.FromSeconds(1));
        await Task.Run(async () =>
            {
                while (_forwarder.Invocations.Count < 2)
                    await Task.Delay(10);
            })
            .WaitAsync(TimeSpan.FromSeconds(5));

        var stopping = Subscriber.StopAsync(CancellationToken.None);
        pending.SetResult();
        await stopping.WaitAsync(TimeSpan.FromSeconds(5));

        _responder.Verify(x => x.AckAsync(), Times.Once);
    }

    private Task RetireClient(string trigger) =>
        trigger switch
        {
            "reconnect" => _fixture.FiksIOClient.Reconnect(),
            "dispose" => _fixture.FiksIOClient.DisposeAsync().AsTask(),
            _ => throw new ArgumentOutOfRangeException(nameof(trigger)),
        };

    private CancellationToken ForwardToken() =>
        Assert.IsType<CancellationToken>(Assert.Single(_forwarder.Invocations).Arguments[4]);

    private TaskCompletionSource DelayForward()
    {
        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _forwarder.Reset();
        _forwarder
            .Setup(x =>
                x.ForwardReply(
                    _address,
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns((Guid _, string _, string _, string _, CancellationToken token) => pending.Task.WaitAsync(token));
        return pending;
    }

    [Fact]
    public async Task Reconnect_EndsTheHoldAndIgnoresLateShutdownFromTheRetiredClient()
    {
        await StartDelivery(ServiceTaskReplyForwardOutcome.EngineUnavailable);
        await _time.ExpectDelay(1);
        await _fixture.FiksIOClient.Reconnect().WaitAsync(TimeSpan.FromSeconds(5));
        _responder.VerifyNoOtherCalls();

        await Deliver(_address);
        await _time.ExpectDelay(1);
        await SignalShutdown(channel: false);
        _forwarder.Reset();
        _time.Advance(TimeSpan.FromSeconds(1));
        await WaitForDelivery();
        _responder.Verify(x => x.AckAsync(), Times.Once);
    }

    private FiksIOAmqpWatcher Watcher =>
        Assert.IsType<FiksIOAmqpWatcher>(_fixture.FiksIOClientFactoryMock.Invocations[0].Arguments[1]);

    private Task SignalShutdown(bool channel)
    {
        var reason = new ShutdownEventArgs(ShutdownInitiator.Peer, 320, "connection forced");
        return channel ? Watcher.HandleChannelShutdown(this, reason) : Watcher.HandleConnectionShutdown(this, reason);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Shutdown_DuringRetryOrBeforeTheWaitLeavesTheReplyUnsettled(bool duringForward)
    {
        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await StartDelivery(ServiceTaskReplyForwardOutcome.EngineUnavailable, duringForward ? pending.Task : null);
        if (!duringForward)
            await _time.ExpectDelay(1);
        var stopping = Subscriber.StopAsync(CancellationToken.None);
        pending.SetResult();
        await WaitForDelivery();
        await stopping.WaitAsync(TimeSpan.FromSeconds(5));
        _responder.VerifyNoOtherCalls();
        VerifyLog(LogLevel.Error, "Retrying in", duringForward ? Times.Never() : Times.Once());
    }

    private void VerifyLog(LogLevel level, string message, Times times) =>
        _logger.Verify(TestHelpers.MatchLogEntry(level, message, _logger.Object), times);

    private Task WaitForDelivery() => _fixture.FiksIOClient.WaitForDelivery().WaitAsync(TimeSpan.FromSeconds(5));

    private async Task StartDelivery(ServiceTaskReplyForwardOutcome? outcome, Task? pending = null)
    {
        FailForwarding(outcome, pending);
        await Subscriber.StartAsync(CancellationToken.None);
        await _time.ExpectDelay(15);
        await Deliver(_address);
    }

    private void FailForwarding(ServiceTaskReplyForwardOutcome? outcome, Task? pending = null)
    {
        _forwarder
            .Setup(x =>
                x.ForwardReply(
                    _address,
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(async () =>
            {
                if (pending is not null)
                    await pending;
                if (outcome is null)
                    throw new IOException();
                throw new ServiceTaskReplyForwardException(outcome.Value, _address, "key", outcome.Value.ToString());
            });
    }

    private Task Deliver(Guid address) => _subscriptions[^1](Message(address)).WaitAsync(TimeSpan.FromSeconds(5));

    private MottattMeldingArgs Message(Guid address)
    {
        var message = Mock.Of<IMottattMelding>(x =>
            x.KlientKorrelasjonsId == address.ToString().ToUrlSafeBase64()
            && x.MeldingType == "reply"
            && x.MeldingId == _messageId
        );
        return new MottattMeldingArgs(message, _responder.Object);
    }

    private sealed class SubscriptionClock : FakeTimeProvider
    {
        // A retry and the subscription monitor can schedule timers in either order on the same tick.
        private readonly Channel<TimeSpan> _ticks = Channel.CreateUnbounded<TimeSpan>();
        private readonly Channel<TimeSpan> _delays = Channel.CreateUnbounded<TimeSpan>();

        private Channel<TimeSpan> Timers(TimeSpan delay) => delay == TimeSpan.FromSeconds(15) ? _ticks : _delays;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = base.CreateTimer(callback, state, dueTime, period);
            Timers(dueTime).Writer.TryWrite(dueTime);
            return timer;
        }

        public async Task ExpectDelay(int seconds) =>
            Assert.Equal(
                TimeSpan.FromSeconds(seconds),
                await Timers(TimeSpan.FromSeconds(seconds))
                    .Reader.ReadAsync()
                    .AsTask()
                    .WaitAsync(TimeSpan.FromSeconds(10))
            );

        public async Task AdvanceDelay(int seconds)
        {
            await ExpectDelay(seconds);
            Advance(TimeSpan.FromSeconds(seconds));
        }
    }
}
