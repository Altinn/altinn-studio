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

    private static readonly TimeSpan _unexpectedFailureLimit = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan _warningInterval = TimeSpan.FromMinutes(10);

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
            await SubscribeWhenReady();

            TimeSpan? retryDelay = null;
            while (!stoppingToken.IsCancellationRequested)
            {
                await Task.Delay(retryDelay ?? TimeSpan.FromSeconds(15), _timeProvider, stoppingToken);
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
                    retryDelay = null;
                }
                catch (Exception e)
                {
                    _logger.LogError(e, "Failed to reconnect to Fiks IO.");
                    retryDelay = NextDelay(retryDelay);
                }
            }
        }
        finally
        {
            _logger.LogInformation("Fiks Arkiv Service stopping.");
            await _fiksIOClient.DisposeAsync();
        }
    }

    private static TimeSpan NextDelay(TimeSpan? delay) =>
        TimeSpan.FromSeconds(delay is null ? 5 : Math.Min(delay.Value.TotalSeconds * 2, 60));

    // Restarting during a known outage would consume a delivery attempt on every shutdown.
    // Once subscribed, prefetch one and local retries limit each replica to one outstanding reply.
    private async Task SubscribeWhenReady()
    {
        TimeSpan delay = NextDelay(null);
        var nextWarning = _timeProvider.GetUtcNow();
        while (true)
        {
            string? cause = await GetUnavailableReason();
            if (cause is null)
            {
                try
                {
                    await _fiksIOClient.OnMessageReceived(IncomingMessageListener);
                    return;
                }
                catch (Exception e)
                {
                    _logger.LogError(e, "Failed to subscribe to Fiks Arkiv. Retrying in {Delay}.", delay);
                }
            }
            else if (_timeProvider.GetUtcNow() >= nextWarning)
            {
                _logger.LogWarning("Waiting to subscribe to Fiks Arkiv because {Cause}.", cause);
                nextWarning = _timeProvider.GetUtcNow() + _warningInterval;
            }

            await Task.Delay(delay, _timeProvider, _stoppingToken);
            delay = NextDelay(delay);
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

    internal async Task IncomingMessageListener(FiksIOReceivedMessage message)
    {
        Activity? mainActivity = null;

        try
        {
            // Read inside the try so malformed replies follow the environment's error handling.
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
                await message.Responder.Ack();
                return;
            }

            // Turned into a verdict inside this try so the responder call stays covered: a throw from Ack in a
            // sibling catch would escape the listener.
            var result = await ForwardWithRetry(message, replyAddressId, mainActivity);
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

            await message.Responder.Ack();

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

            await message.Responder.Ack();
        }
        finally
        {
            mainActivity?.Dispose();
        }
    }

    private enum Delivery
    {
        Forwarded,
        Undeliverable,
        RequiresRedelivery,
        Unsettled,
    }

    private async Task<Delivery> ForwardWithRetry(
        FiksIOReceivedMessage message,
        Guid replyAddressId,
        Activity? activity
    )
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(
            _stoppingToken,
            message.DeliveryLost,
            message.Watcher?.Retiring ?? default
        );
        long started = _timeProvider.GetTimestamp();
        int attempt = 0;
        TimeSpan nextWarning = _warningInterval;

        Delivery RecordLastFailure(Delivery result, Exception failure)
        {
            if (attempt > 0)
                activity?.AddException(failure);
            return result;
        }

        if (cancellation.IsCancellationRequested)
            return Delivery.Unsettled;

        while (true)
        {
            try
            {
                await ForwardReply(message, replyAddressId, attempt == 0);
                return Delivery.Forwarded;
            }
            catch (Exception e)
            {
                var forwardFailure = e as ServiceTaskReplyForwardException;
                if (forwardFailure is null && !cancellation.IsCancellationRequested && !_env.IsProduction())
                    throw;

                if (attempt == 0)
                    activity?.Errored(e);
                if (forwardFailure is { IsTransient: false })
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

                if (cancellation.IsCancellationRequested)
                    return RecordLastFailure(Delivery.Unsettled, e);

                // The engine decides when the mailbox is closed. Unexpected failures, such as an
                // unreadable payload, may never reach the engine and must eventually yield the queue.
                TimeSpan elapsed = _timeProvider.GetElapsedTime(started);
                TimeSpan delay = TimeSpan.FromSeconds(attempt < 5 ? 1 << attempt : 30);
                bool lastWait = forwardFailure is null && elapsed + delay >= _unexpectedFailureLimit;
                string reason = forwardFailure?.Outcome.ToString() ?? e.GetType().Name;
                if (lastWait)
                    delay = _unexpectedFailureLimit - elapsed;
                else
                    LogRetry(message.Message.MessageId, reason, e, elapsed, delay, ref nextWarning);

                if (delay > TimeSpan.Zero)
                {
                    try
                    {
                        await Task.Delay(delay, _timeProvider, cancellation.Token);
                    }
                    catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
                    {
                        return RecordLastFailure(Delivery.Unsettled, e);
                    }
                }

                if (cancellation.IsCancellationRequested)
                    return RecordLastFailure(Delivery.Unsettled, e);
                // Timers can run late or round the final wait down to whole milliseconds.
                if (
                    lastWait
                    || (forwardFailure is null && _timeProvider.GetElapsedTime(started) >= _unexpectedFailureLimit)
                )
                {
                    _logger.LogWarning(
                        e,
                        "Could not forward Fiks Arkiv message {MessageId} ({Reason}) within {RetryLimit}. Requesting redelivery.",
                        message.Message.MessageId,
                        reason,
                        _unexpectedFailureLimit
                    );
                    return RecordLastFailure(Delivery.RequiresRedelivery, e);
                }

                attempt++;
            }
        }
    }

    private void LogRetry(
        Guid messageId,
        string reason,
        Exception failure,
        TimeSpan elapsed,
        TimeSpan delay,
        ref TimeSpan nextWarning
    )
    {
        if (elapsed >= nextWarning)
        {
            _logger.LogWarning(
                "Still holding Fiks Arkiv message {MessageId} after {HeldFor} ({Reason}).",
                messageId,
                elapsed,
                reason
            );
            nextWarning = elapsed + _warningInterval;
        }
        else if (elapsed < _warningInterval)
        {
            _logger.LogWarning(
                failure,
                "Could not forward Fiks Arkiv message {MessageId} ({Reason}). Retrying in {RetryDelay}.",
                messageId,
                reason,
                delay
            );
        }
    }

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
