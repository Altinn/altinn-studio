using System.Diagnostics;
using System.Text.Json;
using Altinn.App.Clients.Fiks.FiksArkiv.Models;
using Altinn.App.Clients.Fiks.FiksIO;
using Altinn.App.Clients.Fiks.FiksIO.Models;
using Altinn.App.Core.Constants;
using Altinn.App.Core.Features;
using Altinn.App.Core.Features.Process;
using Altinn.App.Core.Internal.WorkflowEngine.Authentication;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Altinn.App.Clients.Fiks.FiksArkiv;

/// <summary>
/// Decrypts Fiks IO replies on the live connection and forwards them to waiting service tasks.
/// Pauses consumption while the workflow engine or the app's signing code is unavailable.
/// </summary>
internal sealed class FiksArkivSubscriber : BackgroundService
{
    private readonly ILogger<FiksArkivSubscriber> _logger;
    private readonly IFiksIOClient _fiksIOClient;
    private readonly Telemetry? _telemetry;
    private readonly IHostEnvironment _env;
    private readonly TimeProvider _timeProvider;
    private readonly IServiceScopeFactory _serviceScopeFactory;
    private readonly WorkflowEngineReadiness _readiness;
    private CancellationToken _stoppingToken;

    // The listener and monitor share the outage history and must agree on who owns the last attempt before a pause.
    private readonly Lock _holdLock = new();
    private readonly Dictionary<Guid, long> _firstOutageFailures = [];
    private ReplyHold? _hold;
    private bool _pausing;

    private sealed class ReplyHold
    {
        public TaskCompletionSource PauseRequested { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> Settled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private static readonly TimeSpan _readinessInterval = TimeSpan.FromSeconds(15);

    private static readonly TimeSpan _warningInterval = TimeSpan.FromMinutes(10);

    // Holding costs no delivery attempt. Eight hours waits out an outage that readiness misses and still gives
    // the reply back well inside the one-day archive reply timeout.
    private static readonly TimeSpan _outageHoldLimit = TimeSpan.FromHours(8);
    private static readonly TimeSpan _messageFailureHoldLimit = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan _firstRetryDelay = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan _maxRetryDelay = TimeSpan.FromSeconds(30);

    public FiksArkivSubscriber(
        IFiksIOClient fiksIOClient,
        ILogger<FiksArkivSubscriber> logger,
        IServiceScopeFactory serviceScopeFactory,
        IHostEnvironment env,
        WorkflowEngineReadiness readiness,
        TimeProvider? timeProvider = null,
        Telemetry? telemetry = null
    )
    {
        _logger = logger;
        _fiksIOClient = fiksIOClient;
        _telemetry = telemetry;
        _serviceScopeFactory = serviceScopeFactory;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _env = env;
        _readiness = readiness;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _stoppingToken = stoppingToken;
        try
        {
            _logger.LogInformation("Fiks Arkiv Service starting");
            bool resuming = false;
            while (!stoppingToken.IsCancellationRequested)
            {
                await SubscribeWhenReady(resuming);
                string cause;
                do
                {
                    cause = await MonitorSubscription();
                } while (await RequestPauseAndWaitForSettlement());

                stoppingToken.ThrowIfCancellationRequested();
                _logger.LogWarning("Pausing the Fiks Arkiv subscription because {Cause}.", cause);
                await PauseSubscription();
                resuming = true;
            }
        }
        finally
        {
            _logger.LogInformation("Fiks Arkiv Service stopping.");
            await _fiksIOClient.DisposeAsync();
        }
    }

    private async Task PauseSubscription()
    {
        TimeSpan delay = TimeSpan.FromSeconds(5);
        while (true)
        {
            try
            {
                await _fiksIOClient.PauseSubscription();
                return;
            }
            catch (Exception e)
            {
                // A custom client may still have a live listener. Do not subscribe again until it stops.
                _logger.LogError(e, "Failed to pause the Fiks Arkiv subscription. Retrying in {Delay}.", delay);
                await Task.Delay(delay, _timeProvider, _stoppingToken);
                delay = TimeSpan.FromSeconds(Math.Min(delay.TotalSeconds * 2, 60));
            }
        }
    }

    private async Task SubscribeWhenReady(bool resuming)
    {
        TimeSpan delay = TimeSpan.FromSeconds(5);
        var nextWarning = _timeProvider.GetUtcNow() + _warningInterval;
        bool waiting = resuming;
        while (true)
        {
            if (waiting)
            {
                await Task.Delay(delay, _timeProvider, _stoppingToken);
                delay = TimeSpan.FromSeconds(Math.Min(delay.TotalSeconds * 2, 60));
            }

            string? cause = await GetUnavailableReason();
            if (cause is null)
            {
                try
                {
                    lock (_holdLock)
                    {
                        _firstOutageFailures.Clear();
                        _pausing = false;
                    }
                    await _fiksIOClient.OnMessageReceived(IncomingMessageListener);
                    if (resuming)
                        _logger.LogInformation("Resumed the Fiks Arkiv subscription.");
                    return;
                }
                catch (Exception e)
                {
                    _logger.LogError(e, "Failed to subscribe to Fiks Arkiv. Retrying in {Delay}.", delay);
                    // A failed subscribe can leave an open connection with the listener already registered.
                    lock (_holdLock)
                        _pausing = true;
                    await PauseSubscription();
                    cause = $"Fiks IO subscription failed ({e.GetType().Name})";
                }
            }
            else if (!waiting)
                _logger.LogWarning("Waiting to subscribe to Fiks Arkiv because {Cause}.", cause);

            waiting = true;
            if (_timeProvider.GetUtcNow() >= nextWarning)
            {
                if (!resuming)
                    _logger.LogWarning("Still waiting to subscribe to Fiks Arkiv because {Cause}.", cause);
                else
                    _logger.LogWarning("The Fiks Arkiv subscription is still paused because {Cause}.", cause);
                nextWarning = _timeProvider.GetUtcNow() + _warningInterval;
            }
        }
    }

    private async Task<string> MonitorSubscription()
    {
        bool failedLastCheck = false;
        while (true)
        {
            await Task.Delay(_readinessInterval, _timeProvider, _stoppingToken);
            string? cause = await GetUnavailableReason();
            if (cause is not null && failedLastCheck)
                return cause;
            failedLastCheck = cause is not null;

            try
            {
                if (!await _fiksIOClient.IsHealthy())
                {
                    _logger.LogError("FiksIO Client is unhealthy, reconnecting.");
                    if (_fiksIOClient is FiksIOClient client)
                        await client.ReconnectIfUnhealthy();
                    else
                        await _fiksIOClient.Reconnect();
                }
            }
            catch (Exception e)
            {
                _logger.LogError(e, "Failed to reconnect to Fiks IO.");
                return $"Fiks IO reconnect failed ({e.GetType().Name})";
            }
        }
    }

    private Task<bool> RequestPauseAndWaitForSettlement()
    {
        lock (_holdLock)
        {
            _pausing = true;
            if (_hold is null)
                return Task.FromResult(false);

            _hold.PauseRequested.SetResult();
            return _hold.Settled.Task;
        }
    }

    private async Task<string?> GetUnavailableReason()
    {
        try
        {
            using var scope = _serviceScopeFactory.CreateScope();
            scope.ServiceProvider.GetRequiredService<IWorkflowCallbackSecretProvider>().GetSigningSecret();
        }
        catch (Exception e)
        {
            return $"signing is unavailable ({e.GetType().Name})";
        }

        return await _readiness.GetUnavailableReason(_stoppingToken);
    }

    /// <remarks>
    /// The one decision made here is whether Fiks IO should redeliver, following the forwarder's verdict; a
    /// message with no usable reply address, or a settled outcome, is acknowledged and logged as an error.
    /// Read the message inside the try so malformed replies follow the environment's error handling.
    /// </remarks>
    internal async Task IncomingMessageListener(FiksIOReceivedMessage message)
    {
        lock (_holdLock)
        {
            if (_pausing)
                return;
        }

        Activity? mainActivity = null;
        var hold = new ReplyHold();
        bool settled = false;

        try
        {
            string? correlationId = ReadCorrelationId(message);

            mainActivity = _telemetry?.StartReceiveFiksActivity(
                message.Message.Sender,
                message.Message.MessageId,
                message.Message.MessageType,
                message.Message.SendersReference,
                message.Message.InReplyToMessage,
                correlationId
            );

            _logger.LogInformation(
                "Received message {MessageType}:{MessageId} from {MessageSender}, in reply to {MessageReplyFor} with "
                    + "senders-reference {SendersReference} and correlation-id {CorrelationId}",
                message.Message.MessageType,
                message.Message.MessageId,
                message.Message.Sender,
                message.Message.InReplyToMessage,
                message.Message.SendersReference,
                correlationId
            );

            _telemetry?.RecordFiksMessageReceived(
                message.IsErrorResponse ? Telemetry.Fiks.FiksResult.Error : Telemetry.Fiks.FiksResult.Success
            );

            if (!Guid.TryParse(correlationId, out Guid replyAddressId) || replyAddressId == Guid.Empty)
            {
                _logger.LogError(
                    "Fiks Arkiv message {MessageId} carries no usable correlation id ({CorrelationId}), so there is "
                        + "no way to tell which service task is waiting for it. Acknowledging without forwarding.",
                    message.Message.MessageId,
                    correlationId
                );
                await Acknowledge(message);
                return;
            }

            // Turned into a verdict inside this try so the responder call stays covered: a throw from Ack in a
            // sibling catch would escape the listener.
            var result = await ForwardWithinHoldLimit(message, replyAddressId, mainActivity, hold);
            if (message.DeliveryLost.IsCancellationRequested)
            {
                _logger.LogInformation(
                    "Fiks Arkiv reply {MessageId} went back to Fiks IO when the channel or connection closed.",
                    message.Message.MessageId
                );
                return;
            }

            // An ack or reject frees the prefetch slot. RabbitMQ can then deliver the next reply
            // before the channel closes, counting a return for that reply instead.
            if (result == Delivery.Unsettled)
            {
                if (message.Watcher?.RetirementReason is { } reason)
                    _logger.LogInformation(
                        "Leaving Fiks Arkiv reply {MessageId} unsettled because {Reason}.",
                        message.Message.MessageId,
                        reason
                    );
                return;
            }

            if (result == Delivery.RequiresRedelivery)
            {
                await message.Responder.RejectWithRequeue();
                return;
            }

            await Acknowledge(message);

            settled = true;
            if (result == Delivery.Forwarded)
                _logger.LogInformation("Message {MessageId} forwarded successfully", message.Message.MessageId);
        }
        catch (Exception e)
        {
            _logger.LogError(
                e,
                "Fiks Arkiv MessageReceivedHandler failed with unrecoverable error: {Error}",
                e.Message
            );
            mainActivity?.Errored(e);

            // Outside production a message that cannot be read is acknowledged, so a test queue does not fill up.
            if (_env.IsProduction() || message.Responder.SettlementAttempted)
                throw;

            await Acknowledge(message);
        }
        finally
        {
            lock (_holdLock)
            {
                if (_hold == hold)
                {
                    // The next reply can arrive as soon as we ack, before the monitor runs again.
                    _hold = null;
                    if (settled && hold.PauseRequested.Task.IsCompleted)
                        _pausing = false;
                    hold.Settled.SetResult(settled);
                }
            }
            mainActivity?.Dispose();
        }
    }

    private async Task Acknowledge(FiksIOReceivedMessage message)
    {
        await message.Responder.Ack();
        lock (_holdLock)
            _firstOutageFailures.Remove(message.Message.MessageId);
    }

    // A broker timeout can return a reply without counting a delivery, so the deadline
    // must survive a broker reconnect on this replica.
    private long GetOrRecordFirstOutageFailure(Guid messageId)
    {
        lock (_holdLock)
        {
            long now = _timeProvider.GetTimestamp();
            foreach (var (id, firstFailure) in _firstOutageFailures)
            {
                if (_timeProvider.GetElapsedTime(firstFailure, now) > FiksArkivServiceTask.ArchiveReplyTimeout)
                    _firstOutageFailures.Remove(id);
            }
            _firstOutageFailures.TryAdd(messageId, now);
            return _firstOutageFailures[messageId];
        }
    }

    private enum Delivery
    {
        Forwarded,
        Undeliverable,
        RequiresRedelivery,
        Unsettled,
    }

    // Each return counts toward Fiks IO's delivery limit. A problem with one reply, such as a
    // failed Dokumentlager download, should hold up the queue for less time than a shared outage.
    private async Task<Delivery> ForwardWithinHoldLimit(
        FiksIOReceivedMessage message,
        Guid replyAddressId,
        Activity? activity,
        ReplyHold hold
    )
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(
            _stoppingToken,
            message.DeliveryLost,
            message.Watcher?.Retiring ?? default
        );
        bool firstAttempt = true;
        bool finalAttempt = false;
        long started = _timeProvider.GetTimestamp();
        TimeSpan backoff = _firstRetryDelay;
        TimeSpan nextWarning = _warningInterval;

        Delivery RecordLastFailure(Delivery result, Exception failure)
        {
            if (!firstAttempt)
                activity?.AddException(failure);
            return result;
        }

        if (cancellation.IsCancellationRequested)
            return Delivery.Unsettled;

        while (true)
        {
            try
            {
                await ForwardReply(message, replyAddressId, firstAttempt);
                return Delivery.Forwarded;
            }
            catch (Exception e)
            {
                var forwardFailure = e as ServiceTaskReplyForwardException;
                if (
                    forwardFailure is null
                    && !finalAttempt
                    && !cancellation.IsCancellationRequested
                    && !_env.IsProduction()
                )
                    throw;

                if (firstAttempt)
                    activity?.Errored(e);
                if (forwardFailure is not null && !ShouldRequestRedelivery(forwardFailure))
                {
                    if (message.DeliveryLost.IsCancellationRequested)
                        return RecordLastFailure(Delivery.Unsettled, e);

                    _logger.LogError(
                        e,
                        "Fiks Arkiv message {MessageId} could not be delivered to a waiting service task ({Outcome}) and will not be retried: {Error}",
                        message.Message.MessageId,
                        forwardFailure.Outcome,
                        e.Message
                    );
                    return RecordLastFailure(Delivery.Undeliverable, e);
                }

                bool outage =
                    forwardFailure?.Outcome
                    is ServiceTaskReplyForwardOutcome.EngineUnavailable
                        or ServiceTaskReplyForwardOutcome.SigningUnavailable;
                long since = outage ? GetOrRecordFirstOutageFailure(message.Message.MessageId) : started;

                if (finalAttempt || cancellation.IsCancellationRequested)
                    return RecordLastFailure(Delivery.Unsettled, e);

                lock (_holdLock)
                {
                    if (_pausing && _hold != hold)
                        return RecordLastFailure(Delivery.Unsettled, e);
                    _hold = hold;
                }

                string reason = forwardFailure?.Outcome.ToString() ?? e.GetType().Name;
                TimeSpan limit = outage ? _outageHoldLimit : _messageFailureHoldLimit;
                TimeSpan remaining = limit - _timeProvider.GetElapsedTime(since);
                TimeSpan delay = backoff < remaining ? backoff : remaining;
                var pause = hold.PauseRequested.Task;
                if (!pause.IsCompleted && delay > TimeSpan.Zero)
                {
                    TimeSpan heldFor = _timeProvider.GetElapsedTime(since);
                    if (heldFor >= nextWarning)
                    {
                        _logger.LogWarning(
                            "Still holding Fiks Arkiv message {MessageId} after {HeldFor} ({Reason}).",
                            message.Message.MessageId,
                            heldFor,
                            reason
                        );
                        nextWarning = heldFor + _warningInterval;
                    }
                    else if (heldFor < _warningInterval && delay < remaining)
                    {
                        _logger.LogWarning(
                            e,
                            "Could not forward Fiks Arkiv message {MessageId} ({Reason}). Retrying in {RetryDelay}.",
                            message.Message.MessageId,
                            reason,
                            delay
                        );
                    }
                    await Task.WhenAny(pause, Task.Delay(delay, _timeProvider, cancellation.Token));
                }

                if (cancellation.IsCancellationRequested)
                    return RecordLastFailure(Delivery.Unsettled, e);

                if (pause.IsCompleted)
                {
                    try
                    {
                        // Give the other replicas a full readiness check to stop consuming before this
                        // delivery goes back to the shared queue and can cost another counted return.
                        await Task.Delay(
                            _readinessInterval + WorkflowEngineReadiness.Timeout,
                            _timeProvider,
                            cancellation.Token
                        );
                        finalAttempt = true;
                    }
                    catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
                    {
                        return RecordLastFailure(Delivery.Unsettled, e);
                    }
                }
                else if (_timeProvider.GetElapsedTime(since) >= limit)
                {
                    _logger.LogWarning(
                        e,
                        "Could not forward Fiks Arkiv message {MessageId} ({Reason}) within {HeldFor}. Requesting redelivery.",
                        message.Message.MessageId,
                        reason,
                        limit
                    );
                    return RecordLastFailure(Delivery.RequiresRedelivery, e);
                }

                if (cancellation.IsCancellationRequested)
                    return RecordLastFailure(Delivery.Unsettled, e);
                firstAttempt = false;
                backoff = backoff * 2 < _maxRetryDelay ? backoff * 2 : _maxRetryDelay;
            }
        }
    }

    /// <summary>
    /// Whether Fiks IO should redeliver, decided per <see cref="ServiceTaskReplyForwardException.Outcome"/>
    /// so no verdict is a drifted default. Easy to misread: a reply address with too many replies never frees a
    /// slot, <c>Late</c> never means early, and a rejected submission is wrong rather than badly timed.
    /// </summary>
    private static bool ShouldRequestRedelivery(ServiceTaskReplyForwardException exception) =>
        exception.Outcome switch
        {
            // Nothing left the app, and the callback code is re-read on every call.
            ServiceTaskReplyForwardOutcome.EngineUnavailable => true,
            ServiceTaskReplyForwardOutcome.SigningUnavailable => true,

            ServiceTaskReplyForwardOutcome.Unroutable => false,
            ServiceTaskReplyForwardOutcome.Late => false,
            ServiceTaskReplyForwardOutcome.PayloadTooLarge => false,
            ServiceTaskReplyForwardOutcome.TooManyReplies => false,
            ServiceTaskReplyForwardOutcome.Rejected => false,

            _ => exception.IsTransient,
        };

    private async Task ForwardReply(FiksIOReceivedMessage message, Guid replyAddressId, bool firstAttempt)
    {
        var payloads = await message.Message.GetDecryptedPayloads();
        var storedMessage = new StoredFiksArkivMessage
        {
            MessageId = message.Message.MessageId,
            MessageType = message.Message.MessageType,
            SendersReference = message.Message.SendersReference,
            InReplyToMessage = message.Message.InReplyToMessage,
            CorrelationId = replyAddressId.ToString(),
            Sender = message.Message.Sender,
            Recipient = message.Message.Recipient,
            MessageLifetime = message.Message.MessageLifetime,
            IsReSent = message.Message.IsReSent,
            Headers = message.Message.Headers,
            Payloads =
            [
                .. payloads?.Select(x => new StoredFiksArkivPayload { Filename = x.Filename, Content = x.Content })
                    ?? [],
            ],
        };

        // Per message from a scope: this is a singleton BackgroundService, and holding the transient forwarder
        // would pin its HttpClient for the process lifetime.
        await using AsyncServiceScope scope = _serviceScopeFactory.CreateAsyncScope();
        var forwarder = scope.ServiceProvider.GetRequiredService<IServiceTaskReplyForwarder>();

        if (firstAttempt)
            _logger.LogInformation(
                "Forwarding Fiks Arkiv message {MessageType}:{MessageId} with {PayloadCount} payload(s) to reply address {ReplyAddressId}",
                storedMessage.MessageType,
                storedMessage.MessageId,
                storedMessage.Payloads?.Count ?? 0,
                replyAddressId
            );

        // The Fiks IO message id is the idempotency key, making at-least-once delivery and retries safe. The
        // task type is named, not derived, so an envelope can never be sealed against the wrong handler.
        await forwarder.ForwardReply(
            replyAddressId,
            AltinnTaskTypes.FiksArkiv,
            JsonSerializer.Serialize(storedMessage),
            idempotencyKey: storedMessage.MessageId.ToString()
        );
    }

    /// <summary>
    /// The correlation id, or <c>null</c> when unreadable. The property base64-decodes and throws on anything
    /// else — which other integrations on a shared Fiks IO account routinely send — and since this field routes
    /// the reply, an undecodable one must be an ordinary "none" rather than a fault.
    /// </summary>
    private string? ReadCorrelationId(FiksIOReceivedMessage message)
    {
        try
        {
            return message.Message.CorrelationId;
        }
        catch (Exception e)
        {
            _logger.LogWarning(
                e,
                "Fiks Arkiv message {MessageId} has a correlation id that could not be decoded: {Error}",
                message.Message.MessageId,
                e.Message
            );
            return null;
        }
    }
}
