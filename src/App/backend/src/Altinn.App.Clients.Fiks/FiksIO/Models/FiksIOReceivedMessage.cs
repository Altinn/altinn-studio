using Altinn.App.Clients.Fiks.Constants;
using Altinn.App.Clients.Fiks.Extensions;
using KS.Fiks.IO.Client.Models;
using KS.Fiks.IO.Client.Send;

namespace Altinn.App.Clients.Fiks.FiksIO.Models;

/// <summary>
/// Represents a received Fiks IO message (inbound).
/// </summary>
public sealed record FiksIOReceivedMessage
{
    /// <summary>
    /// The message content.
    /// </summary>
    public FiksIOReceivedMessageContent Message { get; init; }

    /// <summary>
    /// A responder instance that can be used to respond to the message.
    /// </summary>
    public FiksIOMessageResponder Responder { get; init; }

    /// <summary>
    /// Indicates whether this message is an error response or not.
    /// </summary>
    public bool IsErrorResponse =>
        string.IsNullOrWhiteSpace(Message.MessageType) || FiksIOConstants.IsErrorType(Message.MessageType);

    /// <summary>
    /// Indicates whether this message is a receipt response or not.
    /// </summary>
    public bool IsReceiptResponse =>
        string.IsNullOrWhiteSpace(Message.MessageType) || FiksIOConstants.IsReceiptType(Message.MessageType);

    internal CancellationToken ClientRetiring { get; init; }
    internal CancellationToken DeliveryLost { get; init; }

    internal FiksIOReceivedMessage(MottattMeldingArgs mottattMeldingArgs, Action? onSettlementFailure = null)
    {
        Message = new FiksIOReceivedMessageContent(mottattMeldingArgs.Melding);
        Responder = new FiksIOMessageResponder(mottattMeldingArgs.SvarSender, onSettlementFailure);
    }
}

/// <summary>
/// Represents the content of a received Fiks IO message.
/// </summary>
public sealed record FiksIOReceivedMessageContent
{
    /// <summary>
    /// Indicates whether the message has a payload or not.
    /// </summary>
    public bool HasPayload => _mottattMelding.HasPayload;

    /// <summary>
    /// The ID of the message this is a reply to, if any.
    /// </summary>
    public Guid? InReplyToMessage => _mottattMelding.SvarPaMelding;

    /// <summary>
    /// The correlation ID for this message, if any.
    /// </summary>
    public string? CorrelationId => _mottattMelding.KlientKorrelasjonsId?.FromUrlSafeBase64();

    /// <summary>
    /// The message ID.
    /// </summary>
    public Guid MessageId => _mottattMelding.MeldingId;

    /// <summary>
    /// Sender's reference to this message.
    /// </summary>
    public Guid? SendersReference => _mottattMelding.KlientMeldingId;

    /// <summary>
    /// The message type (e.g. no.ks.fiks.arkiv.v1.arkivering.arkivmelding.opprett.kvittering)
    /// </summary>
    public string MessageType => _mottattMelding.MeldingType;

    /// <summary>
    /// The sender's account ID.
    /// </summary>
    public Guid Sender => _mottattMelding.AvsenderKontoId;

    /// <summary>
    /// The recipient's account ID (e.g. you).
    /// </summary>
    public Guid Recipient => _mottattMelding.MottakerKontoId;

    /// <summary>
    /// The message lifetime.
    /// </summary>
    public TimeSpan MessageLifetime => _mottattMelding.Ttl;

    /// <summary>
    /// The message headers.
    /// </summary>
    public Dictionary<string, string> Headers => _mottattMelding.Headere;

    /// <summary>
    /// Indicates whether this message has been re-sent or not.
    /// </summary>
    public bool IsReSent => _mottattMelding.Resendt;

    /// <summary>
    /// Write the encrypted stream to a ZIP file.
    /// </summary>
    /// <param name="outPath"></param>
    /// <returns></returns>
    public Task WriteEncryptedZip(string outPath) => _mottattMelding.WriteEncryptedZip(outPath);

    /// <summary>
    /// Write the decrypted stream to a ZIP file.
    /// </summary>
    /// <param name="outPath"></param>
    /// <returns></returns>
    public Task WriteDecryptedZip(string outPath) => _mottattMelding.WriteDecryptedZip(outPath);

    /// <summary>
    /// Gets the encrypted stream.
    /// </summary>
    public Task<Stream> GetEncryptedStream() => _mottattMelding.EncryptedStream;

    /// <summary>
    /// Gets the decrypted stream.
    /// </summary>
    public Task<Stream> GetDecryptedStream() => _mottattMelding.DecryptedStream;

    /// <summary>
    /// Gets the decrypted payload content as strings. Cached after first call.
    /// </summary>
    public async Task<IReadOnlyList<(string Filename, string Content)>?> GetDecryptedPayloads()
    {
        if (_decryptedPayloadStrings is null && _mottattMelding.HasPayload)
        {
            var decryptedPayloads = await _mottattMelding.DecryptedPayloads;
            _decryptedPayloadStrings = decryptedPayloads.Select(x => (x.Filename, x.Payload.ReadToString())).ToList();
        }

        return _decryptedPayloadStrings;
    }

    private IMottattMelding _mottattMelding { get; }
    private IReadOnlyList<(string, string)>? _decryptedPayloadStrings;

    internal FiksIOReceivedMessageContent(IMottattMelding mottattMelding)
    {
        _mottattMelding = mottattMelding;
    }
}

/// <summary>
/// Message responder for received Fiks IO messages.
/// </summary>
/// <remarks>
/// Call only one of <see cref="Ack"/>, <see cref="Nack"/> or <see cref="RejectWithRequeue"/> per delivery.
/// A second attempt throws <see cref="InvalidOperationException"/> even if the first failed, because the
/// broker may have received it.
/// </remarks>
public sealed record FiksIOMessageResponder
{
    /// <summary>
    /// Respond to the message with a payload.
    /// </summary>
    /// <param name="messageType">The message type to send.</param>
    /// <param name="payload">The payload(s) to attach.</param>
    /// <param name="sendersReference">Your reference.</param>
    /// <param name="cancellationToken">Optional cancellation token.</param>
    /// <returns></returns>
    public async Task<FiksIOMessageResponse> Respond(
        string messageType,
        IEnumerable<FiksIOMessagePayload> payload,
        Guid? sendersReference = null,
        CancellationToken cancellationToken = default
    )
    {
        var response = await _svarSender.Svar(
            messageType,
            [.. payload.Select(x => x.ToPayload())],
            sendersReference,
            cancellationToken
        );
        return new FiksIOMessageResponse(response);
    }

    /// <summary>
    /// Respond to the message without a payload.
    /// </summary>
    /// <param name="messageType">The message type to send.</param>
    /// <param name="sendersReference">Your reference.</param>
    /// <param name="cancellationToken">Optional cancellation token.</param>
    /// <returns></returns>
    public async Task<FiksIOMessageResponse> Respond(
        string messageType,
        Guid? sendersReference = null,
        CancellationToken cancellationToken = default
    )
    {
        var response = await _svarSender.Svar(messageType, sendersReference, cancellationToken);
        return new FiksIOMessageResponse(response);
    }

    /// <summary>
    /// Acknowledge that the message has been consumed.
    /// </summary>
    public Task Ack() => Settle(_svarSender.AckAsync);

    /// <summary>
    /// Acknowledge that the message could not be consumed.
    /// </summary>
    public Task Nack() => Settle(_svarSender.NackAsync);

    /// <summary>
    /// Put the message back in the queue to be consumed again. Each requeue counts as a delivery attempt: once
    /// Fiks IO's delivery limit is reached, the message is dead-lettered and the sender receives an error message.
    /// </summary>
    public Task RejectWithRequeue() => Settle(_svarSender.RejectWithRequeueAsync);

    // Record copies still answer the same RabbitMQ delivery.
    private readonly Settlement _settlement;

    private sealed class Settlement(Action? onFailure)
    {
        public int Attempted;
        public readonly Action? OnFailure = onFailure;
    }

    internal bool SettlementAttempted => Volatile.Read(ref _settlement.Attempted) != 0;

    private async Task Settle(Func<Task> answer)
    {
        if (Interlocked.Exchange(ref _settlement.Attempted, 1) != 0)
            throw new InvalidOperationException("Settlement has already been attempted for this Fiks IO delivery.");

        try
        {
            await answer();
        }
        catch
        {
            _settlement.OnFailure?.Invoke();
            throw;
        }
    }

    private ISvarSender _svarSender { get; init; }

    internal FiksIOMessageResponder(ISvarSender svarSender, Action? onSettlementFailure = null)
    {
        _svarSender = svarSender;
        _settlement = new Settlement(onSettlementFailure);
    }
}
