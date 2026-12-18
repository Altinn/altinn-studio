using System.Diagnostics;
using System.Text.Json;
using Altinn.App.Clients.Fiks.FiksArkiv.Models;
using Altinn.App.Clients.Fiks.FiksIO;
using Altinn.App.Clients.Fiks.FiksIO.Models;
using Altinn.App.Core.Constants;
using Altinn.App.Core.Features;
using Altinn.App.Core.Features.Process;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Altinn.App.Clients.Fiks.FiksArkiv;

/// <summary>
/// Hosts the Fiks IO subscription: keeps the connection alive, and hands each received message to the
/// waiting service task. Nothing else happens here — the subscriber decrypts (only possible on the live
/// connection) and forwards.
/// </summary>
internal sealed class FiksArkivSubscriber : BackgroundService
{
    private readonly ILogger<FiksArkivSubscriber> _logger;
    private readonly IFiksIOClient _fiksIOClient;
    private readonly Telemetry? _telemetry;
    private readonly IHostEnvironment _env;
    private readonly TimeProvider _timeProvider;
    private readonly IServiceScopeFactory _serviceScopeFactory;
    private CancellationToken _stoppingToken;

    internal static readonly TimeSpan RedeliveryHoldLimit = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan _firstRetryDelay = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan _maxRetryDelay = TimeSpan.FromSeconds(30);

    public FiksArkivSubscriber(
        IFiksIOClient fiksIOClient,
        ILogger<FiksArkivSubscriber> logger,
        IServiceScopeFactory serviceScopeFactory,
        IHostEnvironment env,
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
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _stoppingToken = stoppingToken;
        try
        {
            _logger.LogInformation("Fiks Arkiv Service starting");
            await _fiksIOClient.OnMessageReceived(IncomingMessageListener);

            DateTimeOffset nextIteration = GetLoopDelay();
            DateTimeOffset nextHealthCheck = GetHealthCheckDelay();

            // Keep-alive loop
            while (!stoppingToken.IsCancellationRequested)
            {
                TimeSpan delta = nextIteration - _timeProvider.GetUtcNow();
                await Task.Delay(delta > TimeSpan.Zero ? delta : TimeSpan.Zero, _timeProvider, stoppingToken);

                // Perform health check
                if (_timeProvider.GetUtcNow() >= nextHealthCheck)
                {
                    if (await _fiksIOClient.IsHealthy() is false)
                    {
                        _logger.LogError("FiksIO Client is unhealthy, reconnecting.");
                        await _fiksIOClient.Reconnect();
                    }

                    nextHealthCheck = GetHealthCheckDelay();
                }

                nextIteration = GetLoopDelay();
            }
        }
        finally
        {
            _logger.LogInformation("Fiks Arkiv Service stopping.");
            await _fiksIOClient.DisposeAsync();
        }

        return;

        DateTimeOffset GetLoopDelay() => _timeProvider.GetUtcNow() + TimeSpan.FromSeconds(1);
        DateTimeOffset GetHealthCheckDelay() => _timeProvider.GetUtcNow() + TimeSpan.FromMinutes(10);
    }

    /// <remarks>
    /// The one decision made here is whether Fiks IO should redeliver, following the forwarder's verdict; a
    /// message with no usable reply address, or a settled outcome, is acknowledged and logged as an error.
    /// Every read of the message happens inside the try — it came from outside, and a throw above the try
    /// would escape the listener with no log and no acknowledgement.
    /// </remarks>
    internal async Task IncomingMessageListener(FiksIOReceivedMessage message)
    {
        Activity? mainActivity = null;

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
                await message.Responder.Ack();
                return;
            }

            // Turned into a verdict inside this try so the responder call stays covered: a throw from Ack in a
            // sibling catch would escape the listener.
            (bool forwarded, bool requestRedelivery) = await ForwardWithinHoldLimit(
                message,
                replyAddressId,
                mainActivity
            );

            if (requestRedelivery)
            {
                await message.Responder.RejectWithRequeue();
                return;
            }

            await message.Responder.Ack();

            if (forwarded)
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
            // In production only a failing responder ends up here, and Fiks IO redelivers what it never answered.
            if (!_env.IsProduction())
                await message.Responder.Ack();
        }
        finally
        {
            mainActivity?.Dispose();
        }
    }

    /// <summary>
    /// Fiks IO counts every redelivery and dead-letters the message after a few, telling the archive delivery
    /// failed, so a failure that may pass is waited out here first: it is retried with backoff until
    /// <see cref="RedeliveryHoldLimit"/>, and only then is the message handed back. Besides the forwarder's
    /// redeliverable outcomes, that covers reading the message in production: a Dokumentlager download can fail
    /// for a moment, and a private key that does not match is fixed by a redeploy.
    /// </summary>
    private async Task<(bool Forwarded, bool RequestRedelivery)> ForwardWithinHoldLimit(
        FiksIOReceivedMessage message,
        Guid replyAddressId,
        Activity? activity
    )
    {
        TimeSpan held = TimeSpan.Zero;
        TimeSpan backoff = _firstRetryDelay;

        while (true)
        {
            try
            {
                await ForwardReply(message, replyAddressId);
                return (true, false);
            }
            catch (Exception e)
            {
                activity?.Errored(e);
                var forwardFailure = e as ServiceTaskReplyForwardException;

                if (forwardFailure is not null && !ShouldRequestRedelivery(forwardFailure))
                {
                    _logger.LogError(
                        e,
                        "Fiks Arkiv message {MessageId} could not be delivered to a waiting service task ({Outcome}) and will not be retried: {Error}",
                        message.Message.MessageId,
                        forwardFailure.Outcome,
                        e.Message
                    );
                    return (false, false);
                }

                if (forwardFailure is null && !_env.IsProduction())
                    throw;

                string reason = forwardFailure?.Outcome.ToString() ?? e.GetType().Name;
                TimeSpan remaining = RedeliveryHoldLimit - held;
                TimeSpan delay = backoff < remaining ? backoff : remaining;
                if (delay <= TimeSpan.Zero || _stoppingToken.IsCancellationRequested)
                {
                    _logger.LogWarning(
                        e,
                        "Could not forward Fiks Arkiv message {MessageId} ({Reason}) within {HeldFor}. Requesting redelivery.",
                        message.Message.MessageId,
                        reason,
                        held
                    );
                    return (false, true);
                }

                _logger.LogWarning(
                    e,
                    "Could not forward Fiks Arkiv message {MessageId} ({Reason}). Retrying in {RetryDelay}.",
                    message.Message.MessageId,
                    reason,
                    delay
                );

                try
                {
                    await Task.Delay(delay, _timeProvider, _stoppingToken);
                }
                catch (OperationCanceledException) when (_stoppingToken.IsCancellationRequested)
                {
                    return (false, true);
                }

                held += delay;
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

    private async Task ForwardReply(FiksIOReceivedMessage message, Guid replyAddressId)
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
