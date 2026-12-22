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
                        _logger.LogWarning("FiksIO Client is unhealthy, reconnecting.");
                        if (_fiksIOClient is FiksIOClient client)
                            await client.Reconnect(onlyIfUnhealthy: true);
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
                    _logger.LogError(
                        e,
                        "Failed to subscribe to Fiks Arkiv. Retrying in {altinn.fiks.retry.delay}.",
                        delay
                    );
                }
            }
            else if (_timeProvider.GetUtcNow() >= nextWarning)
            {
                _logger.LogWarning("Waiting to subscribe to Fiks Arkiv because {altinn.failure.reason}.", cause);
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
        long startTimestamp = Stopwatch.GetTimestamp();
        Activity? activity = null;
        string? errorType = null;

        try
        {
            string? correlationId = ReadCorrelationId(message);

            activity = _telemetry?.StartProcessFiksActivity(
                message.Message.Recipient,
                message.Message.Sender,
                message.Message.MessageId,
                message.Message.MessageType,
                message.Message.SendersReference,
                message.Message.InReplyToMessage,
                correlationId
            );

            _logger.LogInformation(
                "Received message {altinn.fiks.message.type}:{messaging.message.id} from {altinn.fiks.message.sender}, "
                    + "in reply to {altinn.fiks.message.in_reply_to} with senders reference "
                    + "{altinn.fiks.message.senders_reference} and correlation ID {messaging.message.conversation_id}",
                message.Message.MessageType,
                message.Message.MessageId,
                message.Message.Sender,
                message.Message.InReplyToMessage,
                message.Message.SendersReference,
                correlationId
            );

            if (!Guid.TryParse(correlationId, out Guid replyAddressId) || replyAddressId == Guid.Empty)
            {
                errorType = Telemetry.Fiks.ErrorTypeNoConversationId;
                activity?.Errored(errorType, errorType);
                _logger.LogError(
                    "Fiks Arkiv message {messaging.message.id} carries no usable correlation ID "
                        + "({messaging.message.conversation_id}), so there is no way to tell which service task is "
                        + "waiting for it. Acknowledging without forwarding.",
                    message.Message.MessageId,
                    correlationId
                );
                await message.Responder.Ack();
                return;
            }

            (Delivery result, errorType) = await ForwardWithRetry(message, replyAddressId);
            if (errorType is not null)
                activity?.Errored(errorType, errorType);

            if (message.DeliveryLost.IsCancellationRequested)
            {
                _logger.LogInformation(
                    "Fiks Arkiv reply {messaging.message.id} went back to Fiks IO when the channel or connection closed.",
                    message.Message.MessageId
                );
                return;
            }

            // An ack frees the prefetch slot. RabbitMQ can then deliver the next reply
            // before the channel closes, counting a return for that reply instead.
            if (result == Delivery.Unsettled)
            {
                _logger.LogInformation(
                    "Leaving Fiks Arkiv reply {messaging.message.id} unsettled as the subscription stops.",
                    message.Message.MessageId
                );
                return;
            }

            await message.Responder.Ack();

            if (result == Delivery.Forwarded)
                _logger.LogInformation(
                    "Message {messaging.message.id} forwarded successfully",
                    message.Message.MessageId
                );
        }
        catch (Exception e)
        {
            errorType = Telemetry.Fiks.ErrorType(e);
            activity?.Errored(e);
            _logger.LogError(e, "Fiks Arkiv MessageReceivedHandler failed with unrecoverable error");

            // Outside production a message that cannot be read is acknowledged, so a test queue does not fill up.
            if (_env.IsProduction() || message.Responder.SettlementAttempted)
                throw;

            await message.Responder.Ack();
        }
        finally
        {
            activity?.Dispose();
            _telemetry?.RecordFiksMessageProcessed(startTimestamp, errorType);
        }
    }

    private enum Delivery
    {
        Forwarded,
        Undeliverable,
        Unsettled,
    }

    private async Task<(Delivery Result, string? ErrorType)> ForwardWithRetry(
        FiksIOReceivedMessage message,
        Guid replyAddressId
    )
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(
            _stoppingToken,
            message.DeliveryLost,
            message.ClientRetiring
        );
        long started = _timeProvider.GetTimestamp();
        int attempt = 0;
        TimeSpan nextWarning = _warningInterval;

        if (cancellation.IsCancellationRequested)
            return (Delivery.Unsettled, null);

        while (true)
        {
            try
            {
                await ForwardReply(message, replyAddressId, attempt == 0);
                return (Delivery.Forwarded, null);
            }
            catch (Exception e)
            {
                var forwardFailure = e as ServiceTaskReplyForwardException;
                if (forwardFailure is null && !cancellation.IsCancellationRequested && !_env.IsProduction())
                    throw;

                string errorType = forwardFailure is null
                    ? Telemetry.Fiks.ErrorType(e)
                    : Telemetry.Fiks.ErrorType(forwardFailure.Outcome);
                if (forwardFailure is { IsTransient: false })
                {
                    if (message.DeliveryLost.IsCancellationRequested)
                        return (Delivery.Unsettled, errorType);

                    _logger.LogError(
                        e,
                        "Fiks Arkiv message {messaging.message.id} could not be delivered to a waiting service task "
                            + "({error.type}) and will not be retried",
                        message.Message.MessageId,
                        errorType
                    );
                    return (Delivery.Undeliverable, errorType);
                }

                if (cancellation.IsCancellationRequested)
                    return (Delivery.Unsettled, errorType);

                // Retry locally because each requeue counts toward Fiks IO's delivery limit.
                TimeSpan delay = TimeSpan.FromSeconds(attempt < 5 ? 1 << attempt : 30);
                LogRetry(
                    message.Message.MessageId,
                    errorType,
                    e,
                    _timeProvider.GetElapsedTime(started),
                    delay,
                    ref nextWarning
                );

                try
                {
                    await Task.Delay(delay, _timeProvider, cancellation.Token);
                }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
                {
                    return (Delivery.Unsettled, errorType);
                }

                if (cancellation.IsCancellationRequested)
                    return (Delivery.Unsettled, errorType);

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
                "Still holding Fiks Arkiv message {messaging.message.id} after {altinn.fiks.message.held_for} ({error.type}).",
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
                "Could not forward Fiks Arkiv message {messaging.message.id} ({error.type}). Retrying in {altinn.fiks.retry.delay}.",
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
                "Forwarding Fiks Arkiv message {altinn.fiks.message.type}:{messaging.message.id} with "
                    + "{altinn.fiks.message.payloads.count} payload(s) to reply address {messaging.message.conversation_id}",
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
                "Fiks Arkiv message {messaging.message.id} has a correlation ID that could not be decoded",
                message.Message.MessageId
            );
            return null;
        }
    }
}
