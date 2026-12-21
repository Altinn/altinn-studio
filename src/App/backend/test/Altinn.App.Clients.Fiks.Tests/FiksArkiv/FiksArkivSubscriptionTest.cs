using System.Diagnostics;
using System.Net;
using System.Threading.Channels;
using Altinn.App.Clients.Fiks.Extensions;
using Altinn.App.Clients.Fiks.FiksArkiv;
using Altinn.App.Clients.Fiks.FiksIO;
using Altinn.App.Clients.Fiks.FiksIO.Models;
using Altinn.App.Core.Configuration;
using Altinn.App.Core.Features;
using Altinn.App.Core.Features.Process;
using Altinn.App.Core.Infrastructure.Clients.Secrets;
using Altinn.App.Core.Internal.WorkflowEngine.Authentication;
using Altinn.App.Core.Models;
using KS.Fiks.IO.Client.Amqp;
using KS.Fiks.IO.Client.Configuration;
using KS.Fiks.IO.Client.Models;
using KS.Fiks.IO.Client.Send;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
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
    private readonly Mock<IWorkflowCallbackSecretProvider> _signing = new();
    private readonly Mock<ISvarSender> _responder = new();
    private readonly Mock<ExternalClient> _client = new();
    private readonly Mock<ILogger<FiksArkivSubscriber>> _logger = new();
    private readonly Mock<ILogger<WorkflowEngineReadiness>> _readinessLogger = new();
    private readonly TestFixture _fixture;
    private readonly ReadinessHandler _engine = new();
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
            services.AddSingleton(_signing.Object);
            services.AddSingleton(_logger.Object);
            services.AddSingleton(_readinessLogger.Object);
        });
        _fixture
            .HttpClientFactoryMock.Setup(x => x.CreateClient(nameof(WorkflowEngineReadiness)))
            .Returns(() => new HttpClient(_engine, disposeHandler: false));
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
        _engine.Dispose();
    }

    [Fact]
    public void ReadinessClient_TimesOutAfterFiveSecondsAndDoesNotFollowRedirects()
    {
        var services = new ServiceCollection();
        services.AddFiksArkiv();
        using var provider = services.BuildServiceProvider();
        const string name = nameof(WorkflowEngineReadiness);
        using var client = provider.GetRequiredService<IHttpClientFactory>().CreateClient(name);
        var handler = provider.GetRequiredService<IHttpMessageHandlerFactory>().CreateHandler(name);
        while (handler is DelegatingHandler wrapper)
            handler = wrapper.InnerHandler;

        Assert.Equal(TimeSpan.FromSeconds(5), client.Timeout);
        Assert.False(Assert.IsType<HttpClientHandler>(handler).AllowAutoRedirect);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.NotImplemented)]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Redirect)]
    [InlineData(HttpStatusCode.RequestTimeout)]
    public async Task Startup_UnexpectedStatusIsLoggedAtDebugAndAllowsSubscription(HttpStatusCode status)
    {
        _engine.Status = status;
        await Subscriber.StartAsync(CancellationToken.None);
        await _time.ExpectDelay(15);
        Assert.Single(_subscriptions);
        _readinessLogger.Verify(
            TestHelpers.MatchLogEntry(LogLevel.Debug, status.ToString(), _readinessLogger.Object),
            Times.Once
        );
    }

    [Theory]
    [InlineData(HttpStatusCode.BadGateway, "HTTP 502")]
    [InlineData(HttpStatusCode.ServiceUnavailable, "HTTP 503")]
    [InlineData(HttpStatusCode.GatewayTimeout, "HTTP 504")]
    [InlineData(null, "HttpRequestException", typeof(HttpRequestException))]
    [InlineData(null, "TaskCanceledException", typeof(TaskCanceledException))]
    public async Task Startup_WaitsForAnUnhealthyOrUnreachableEngine(
        HttpStatusCode? status,
        string reason,
        Type? failure = null
    )
    {
        _engine.Status = status;
        _engine.Failure = failure;
        await Subscriber.StartAsync(CancellationToken.None);
        await _time.ExpectDelay(5);
        Assert.Empty(_subscriptions);
        VerifyLog(LogLevel.Warning, "Waiting to subscribe to Fiks Arkiv", Times.Once());
        VerifyLog(LogLevel.Warning, reason, Times.Once());
        _engine.Status = HttpStatusCode.OK;
        _engine.Failure = null;
        _time.Advance(TimeSpan.FromSeconds(5));
        await _time.ExpectDelay(15);
        Assert.Single(_subscriptions);
    }

    [Theory]
    [InlineData(null, nameof(NullReferenceException))]
    [InlineData("relative", nameof(InvalidOperationException))]
    public async Task Startup_InvalidReadinessEndpointDelaysSubscriptionUntilCorrected(string? endpoint, string failure)
    {
        var settings = _fixture.App.Services.GetRequiredService<IOptionsMonitor<PlatformSettings>>().CurrentValue;
        string original = settings.ApiWorkflowEngineEndpoint;
        settings.ApiWorkflowEngineEndpoint = endpoint!;
        await Subscriber.StartAsync(CancellationToken.None);
        await _time.ExpectDelay(5);
        Assert.Empty(_subscriptions);
        VerifyLog(LogLevel.Warning, $"workflow engine unreachable ({failure})", Times.Once());
        settings.ApiWorkflowEngineEndpoint = original;
        _time.Advance(TimeSpan.FromSeconds(5));
        await _time.ExpectDelay(15);
        Assert.Single(_subscriptions);
    }

    [Fact]
    public async Task Startup_ReadinessClientCreationFailureDelaysSubscription()
    {
        _fixture
            .HttpClientFactoryMock.Setup(x => x.CreateClient(nameof(WorkflowEngineReadiness)))
            .Throws(new IOException());
        await Subscriber.StartAsync(CancellationToken.None);
        await _time.ExpectDelay(5);
        Assert.Empty(_subscriptions);
        VerifyLog(LogLevel.Warning, "workflow engine unreachable (IOException)", Times.Once());
    }

    [Fact]
    public async Task Readiness_ShutdownCancellationPropagates()
    {
        var readiness = _fixture.App.Services.GetRequiredService<WorkflowEngineReadiness>();
        using var stopping = new CancellationTokenSource();
        await stopping.CancelAsync();
        _engine.Failure = typeof(TaskCanceledException);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => readiness.GetUnavailableReason(stopping.Token));
    }

    [Fact]
    public async Task Startup_SigningFailureKeepsWaitingUntilSigningRecovers()
    {
        _signing.Setup(x => x.GetSigningSecret()).Throws(new InvalidOperationException());
        await Subscriber.StartAsync(CancellationToken.None);
        await _time.ExpectDelay(5);
        const string reason =
            "Waiting to subscribe to Fiks Arkiv because signing is unavailable (InvalidOperationException)";
        VerifyLog(LogLevel.Warning, reason, Times.Once());
        _time.Advance(TimeSpan.FromMinutes(10));
        await _time.ExpectDelay(10);
        Assert.Empty(_subscriptions);
        VerifyLog(LogLevel.Warning, reason, Times.Exactly(2));
        _signing.Setup(x => x.GetSigningSecret()).Returns(new AppCode());
        _time.Advance(TimeSpan.FromSeconds(10));
        await _time.ExpectDelay(15);
        Assert.Single(_subscriptions);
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
    public async Task SubscriptionFailureOnAnOpenClient_RetiresItsWatcherBeforeRetrying()
    {
        await _fixture.FiksIOClient.InitializeFiksIOClient();
        _failSubscription = true;
        await Subscriber.StartAsync(CancellationToken.None);
        await _time.ExpectDelay(5);

        Assert.True(Watcher.Retiring.IsCancellationRequested);
        _failSubscription = false;
        _time.Advance(TimeSpan.FromSeconds(5));
        await _time.ExpectDelay(15);

        Assert.Single(_subscriptions);
        Assert.Equal(2, _fixture.FiksIOClientFactoryMock.Invocations.Count);
    }

    [Fact]
    public async Task ReadinessFailuresAfterStartup_LeaveTheReplyOnTheSameConnection()
    {
        await StartDelivery(ServiceTaskReplyForwardOutcome.EngineUnavailable);
        await _time.ExpectDelay(1);
        _engine.Status = HttpStatusCode.ServiceUnavailable;
        for (int i = 0; i < 3; i++)
        {
            _time.Advance(TimeSpan.FromSeconds(15));
            await _time.ExpectDelay(15);
        }

        _forwarder.Reset();
        _time.Advance(TimeSpan.FromSeconds(30));
        await WaitForDelivery();

        _responder.Verify(x => x.AckAsync(), Times.Once);
        _responder.VerifyNoOtherCalls();
        _client.Verify(x => x.DisposeAsync(), Times.Never);
        _fixture.HttpClientFactoryMock.Verify(x => x.CreateClient(nameof(WorkflowEngineReadiness)), Times.Once);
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
    public async Task Outage_RetriesAndWarnsEveryTenMinutes(ServiceTaskReplyForwardOutcome outcome)
    {
        await StartDelivery(outcome);
        foreach (int seconds in new[] { 1, 2, 4, 8, 16 })
            await _time.AdvanceDelay(seconds);
        await _time.ExpectDelay(30);
        _time.Advance(TimeSpan.FromMinutes(9.5) - TimeSpan.FromSeconds(31));
        await _time.ExpectDelay(30);
        VerifyLog(LogLevel.Warning, "Still holding", Times.Never());
        VerifyLog(LogLevel.Warning, "Retrying in", Times.Exactly(7));
        _logger.Invocations.Clear();

        _time.Advance(TimeSpan.FromSeconds(30));
        await _time.ExpectDelay(30);
        VerifyLog(LogLevel.Warning, $"Still holding Fiks Arkiv message {_messageId} after 00:10:00", Times.Once());
        _time.Advance(TimeSpan.FromSeconds(30));
        await _time.ExpectDelay(30);
        VerifyLog(LogLevel.Warning, outcome.ToString(), Times.Once());
        _time.Advance(TimeSpan.FromMinutes(9.5));
        await _time.ExpectDelay(30);
        VerifyLog(LogLevel.Warning, outcome.ToString(), Times.Exactly(2));
        VerifyLog(LogLevel.Warning, "Retrying in", Times.Never());

        _forwarder.Reset();
        _time.Advance(TimeSpan.FromSeconds(30));
        await WaitForDelivery();
        Assert.Single(_forwarder.Invocations);
        _responder.Verify(x => x.AckAsync(), Times.Once);
        _responder.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RedeliveredReply_ChannelOrConnectionLossDoesNotRestartTheEightHours(bool channel)
    {
        await StartDelivery(ServiceTaskReplyForwardOutcome.EngineUnavailable);
        await _time.ExpectDelay(1);
        await SignalShutdown(channel);
        await WaitForDelivery();

        _time.Advance(TimeSpan.FromHours(1));
        await Deliver(_address);
        await _time.ExpectDelay(1);
        _time.Advance(TimeSpan.FromMinutes(10));
        await _time.ExpectDelay(2);
        VerifyLog(LogLevel.Warning, "after 01:10:00", Times.Once());
        _time.Advance(TimeSpan.FromHours(7) - TimeSpan.FromMinutes(10) - TimeSpan.FromSeconds(1));
        await _time.AdvanceDelay(1);
        await WaitForDelivery();

        _responder.Verify(x => x.RejectWithRequeueAsync(), Times.Once);
        _responder.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(8)]
    [InlineData(23)]
    public async Task RedeliveredReply_ExhaustedDeadlineWithinADay_RequeuesOnTheFirstFailure(int hours)
    {
        await StartDelivery(ServiceTaskReplyForwardOutcome.SigningUnavailable);
        await _time.ExpectDelay(1);
        await SignalShutdown(channel: true);
        await WaitForDelivery();
        _time.Advance(TimeSpan.FromHours(hours));
        _forwarder.Invocations.Clear();
        _responder.Invocations.Clear();

        Activity? receive = null;
        using var listener = ListenForReceive(activity => receive = activity);
        await Deliver(_address);
        await WaitForDelivery();

        AssertReceiveFailures(receive, "SigningUnavailable");
        Assert.Single(_forwarder.Invocations);
        _responder.Verify(x => x.RejectWithRequeueAsync(), Times.Once);
        _responder.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(null)]
    [InlineData(ServiceTaskReplyForwardOutcome.Rejected)]
    public async Task RedeliveredReply_AcknowledgementClearsTheFirstFailure(ServiceTaskReplyForwardOutcome? verdict)
    {
        await StartDelivery(ServiceTaskReplyForwardOutcome.EngineUnavailable);
        await _time.ExpectDelay(1);
        _forwarder.Reset();
        if (verdict is not null)
            FailForwarding(verdict);
        _time.Advance(TimeSpan.FromSeconds(1));
        await WaitForDelivery();
        _time.Advance(TimeSpan.FromHours(9));
        FailForwarding(ServiceTaskReplyForwardOutcome.EngineUnavailable);
        await AssertDeliveryRetries(_messageId);
        _responder.Verify(x => x.AckAsync(), Times.Exactly(2));
        _responder.VerifyNoOtherCalls();
    }

    private async Task AssertDeliveryRetries(Guid messageId)
    {
        await Deliver(_address, messageId: messageId);
        await _time.ExpectDelay(1);
        _forwarder.Reset();
        _time.Advance(TimeSpan.FromSeconds(1));
        await WaitForDelivery();
    }

    [Fact]
    public async Task FailedRequeue_PreservesTheExpiredDeadlineAcrossRecovery()
    {
        _responder
            .SetupSequence(x => x.RejectWithRequeueAsync())
            .ThrowsAsync(new IOException())
            .Returns(Task.CompletedTask);
        await StartDelivery(ServiceTaskReplyForwardOutcome.EngineUnavailable);
        await _time.ExpectDelay(1);
        _time.Advance(TimeSpan.FromHours(8));
        await WaitForDelivery();
        await Watcher.Recovery!.WaitAsync(TimeSpan.FromSeconds(10));

        await Deliver(_address);
        await WaitForDelivery();

        _responder.Verify(x => x.RejectWithRequeueAsync(), Times.Exactly(2));
        _responder.VerifyNoOtherCalls();
        Assert.Equal(2, _forwarder.Invocations.Count);
    }

    [Fact]
    public async Task AfterAnIntentionalReturn_TheSameReplyGetsAnotherEightHours()
    {
        await StartDelivery(ServiceTaskReplyForwardOutcome.EngineUnavailable);
        await _time.ExpectDelay(1);
        _time.Advance(TimeSpan.FromHours(8));
        await WaitForDelivery();
        _responder.Verify(x => x.RejectWithRequeueAsync(), Times.Once);

        await Deliver(_address);
        await _time.ExpectDelay(1);
        _time.Advance(TimeSpan.FromHours(8) - TimeSpan.FromSeconds(1));
        await _time.AdvanceDelay(1);
        await WaitForDelivery();
        _responder.Verify(x => x.RejectWithRequeueAsync(), Times.Exactly(2));
    }

    [Fact]
    public async Task RedeliveredReply_AfterTenMinutes_WarnsImmediatelyAndEveryTenMinutesWithoutRetryWarnings()
    {
        await StartDelivery(ServiceTaskReplyForwardOutcome.EngineUnavailable);
        await _time.ExpectDelay(1);
        await SignalShutdown(channel: true);
        await WaitForDelivery();
        _time.Advance(TimeSpan.FromMinutes(30));
        _logger.Invocations.Clear();

        await Deliver(_address);
        await _time.ExpectDelay(1);
        VerifyLog(LogLevel.Warning, "Still holding", Times.Once());
        _time.Advance(TimeSpan.FromMinutes(10) - TimeSpan.FromSeconds(2));
        await _time.ExpectDelay(2);
        VerifyLog(LogLevel.Warning, "Still holding", Times.Once());
        _time.Advance(TimeSpan.FromSeconds(2));
        await _time.ExpectDelay(4);
        VerifyLog(LogLevel.Warning, "Still holding", Times.Exactly(2));
        VerifyLog(LogLevel.Warning, "Retrying in", Times.Never());
        VerifyLog(LogLevel.Information, "Forwarding Fiks Arkiv message", Times.Once());
    }

    [Theory]
    [InlineData(ServiceTaskReplyForwardOutcome.SigningUnavailable)]
    [InlineData(ServiceTaskReplyForwardOutcome.Rejected)]
    [InlineData(null)]
    public async Task ReceiveSpan_RecordsOnlyTheFirstAndLastFailures(ServiceTaskReplyForwardOutcome? lastFailure)
    {
        Activity? receive = null;
        using var listener = ListenForReceive(activity => receive = activity);
        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await StartDelivery(ServiceTaskReplyForwardOutcome.EngineUnavailable, pending.Task);
        _time.Advance(TimeSpan.FromMinutes(10));
        pending.SetResult();
        await _time.AdvanceDelay(1);
        await _time.ExpectDelay(2);
        Assert.NotNull(receive);
        Assert.Equal(ActivityStatusCode.Error, receive.Status);
        Assert.Single(receive.Events, e => e.Name == "exception");

        FailForwarding(lastFailure);
        _time.Advance(TimeSpan.FromHours(8) - TimeSpan.FromSeconds(2));
        if (lastFailure == ServiceTaskReplyForwardOutcome.SigningUnavailable)
            await _time.AdvanceDelay(1);
        await WaitForDelivery();

        AssertReceiveFailures(receive, "EngineUnavailable", lastFailure?.ToString() ?? new IOException().Message);
    }

    [Fact]
    public async Task ReceiveSpan_RecordsAPermanentVerdictOnTheFirstAttemptOnlyOnce()
    {
        Activity? receive = null;
        using var listener = ListenForReceive(activity => receive = activity);
        await StartDelivery(ServiceTaskReplyForwardOutcome.Rejected);
        await WaitForDelivery();

        AssertReceiveFailures(receive, "Rejected");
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

        AssertReceiveFailures(receive, "EngineUnavailable", "SigningUnavailable");
    }

    private static void AssertReceiveFailures(Activity? receive, params string[] messages)
    {
        Assert.NotNull(receive);
        Assert.Equal(ActivityStatusCode.Error, receive.Status);
        Assert.Equal(
            messages,
            receive
                .Events.Where(e => e.Name == "exception")
                .Select(e => e.Tags.Single(t => t.Key == "exception.message").Value)
        );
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
                if (activity.OperationName == "fiks.receive")
                    onReceive(activity);
            },
        };
        ActivitySource.AddActivityListener(listener);
        return listener;
    }

    [Theory]
    [InlineData(ServiceTaskReplyForwardOutcome.EngineUnavailable, 480)]
    [InlineData(ServiceTaskReplyForwardOutcome.SigningUnavailable, 480)]
    [InlineData(null, 2)]
    public async Task ExhaustedHold_RequeuesOnceAndKeepsTheSubscriptionOpen(
        ServiceTaskReplyForwardOutcome? outcome,
        int minutes
    )
    {
        _fixture.HostEnvironmentMock.Setup(x => x.EnvironmentName).Returns("Production");
        await StartDelivery(outcome);
        foreach (int seconds in new[] { 1, 2, 4, 8, 16 })
            await _time.AdvanceDelay(seconds);
        await _time.ExpectDelay(30);
        if (outcome is not null)
        {
            _time.Advance(TimeSpan.FromMinutes(10));
            await _time.ExpectDelay(30);
            _time.Advance(TimeSpan.FromMinutes(minutes - 11));
        }
        else
            _time.Advance(TimeSpan.FromMinutes(minutes - 1));
        await _time.AdvanceDelay(29);
        await WaitForDelivery();
        _responder.Verify(x => x.RejectWithRequeueAsync(), Times.Once);
        _responder.VerifyNoOtherCalls();
        VerifyLog(LogLevel.Warning, $"within {TimeSpan.FromMinutes(minutes)}. Requesting redelivery", Times.Once());
        _time.Advance(TimeSpan.FromSeconds(15));
        Assert.True(await _fixture.FiksIOClient.IsHealthy());
        _client.Verify(x => x.DisposeAsync(), Times.Never);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(5)]
    public async Task MessageFailureHoldLimit_IncludesTimeSpentForwarding(int secondsPastLimit)
    {
        _fixture.HostEnvironmentMock.Setup(x => x.EnvironmentName).Returns("Production");
        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await StartDelivery(null, pending.Task);
        _time.Advance(TimeSpan.FromMinutes(2) + TimeSpan.FromSeconds(secondsPastLimit));
        pending.SetResult();
        if (secondsPastLimit < 0)
            await _time.AdvanceDelay(-secondsPastLimit);
        await WaitForDelivery();

        Assert.Single(_forwarder.Invocations);
        _responder.Verify(x => x.RejectWithRequeueAsync(), Times.Once);
    }

    [Fact]
    public async Task FailedAcknowledgement_RecoversTheSubscriptionWithoutAcknowledgingAgain()
    {
        _responder.Setup(x => x.AckAsync()).ThrowsAsync(new IOException());
        await Subscriber.StartAsync(CancellationToken.None);
        await _time.ExpectDelay(15);

        await Deliver(_address);
        await WaitForDelivery();
        await Watcher.Recovery!.WaitAsync(TimeSpan.FromSeconds(10));

        _responder.Verify(x => x.AckAsync(), Times.Once);
        _responder.VerifyNoOtherCalls();
        Assert.Equal(2, _subscriptions.Count);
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

    [Theory]
    [InlineData("dispose", "the client is shutting down")]
    [InlineData("cancel", "the broker cancelled the subscription")]
    public async Task RetiringClient_InterruptsTheRetryWaitAndLeavesTheReplyUnsettled(string trigger, string reason)
    {
        await StartDelivery(ServiceTaskReplyForwardOutcome.EngineUnavailable);
        await _time.ExpectDelay(1);
        await RetireClient(trigger).WaitAsync(TimeSpan.FromSeconds(5));

        _responder.VerifyNoOtherCalls();
        Assert.Single(_forwarder.Invocations);
        VerifyLog(LogLevel.Information, reason, Times.Once());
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
            "cancel" => CancelSubscription(),
            _ => throw new ArgumentOutOfRangeException(nameof(trigger)),
        };

    private async Task CancelSubscription()
    {
        await Watcher.HandleBasicChannelCancel("consumer");
        await Watcher.Recovery!;
    }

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
        VerifyLog(LogLevel.Information, "the client is reconnecting", Times.Once());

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
        VerifyLog(LogLevel.Warning, "Retrying in", duringForward ? Times.Never() : Times.Once());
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

    private Task Deliver(Guid address, Guid? messageId = null) =>
        _subscriptions[^1](Message(address, messageId)).WaitAsync(TimeSpan.FromSeconds(5));

    private MottattMeldingArgs Message(Guid address, Guid? messageId = null)
    {
        var message = Mock.Of<IMottattMelding>(x =>
            x.KlientKorrelasjonsId == address.ToString().ToUrlSafeBase64()
            && x.MeldingType == "reply"
            && x.MeldingId == (messageId ?? _messageId)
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

    private sealed class ReadinessHandler : HttpMessageHandler
    {
        public Type? Failure { get; set; }
        public HttpStatusCode? Status { get; set; } = HttpStatusCode.OK;

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        )
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("http://localhost:9090/api/v1/health/ready", request.RequestUri?.AbsoluteUri);
            if (Failure == typeof(TaskCanceledException))
                throw new TaskCanceledException();
            if (Failure == typeof(HttpRequestException))
                throw new HttpRequestException();
            return Task.FromResult(new HttpResponseMessage(Status ?? throw new InvalidOperationException()));
        }
    }
}
