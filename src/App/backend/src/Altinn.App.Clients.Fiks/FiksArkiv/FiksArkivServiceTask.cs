using System.Text.Json;
using Altinn.App.Clients.Fiks.Constants;
using Altinn.App.Clients.Fiks.Exceptions;
using Altinn.App.Clients.Fiks.Extensions;
using Altinn.App.Clients.Fiks.FiksArkiv.Models;
using Altinn.App.Clients.Fiks.FiksIO;
using Altinn.App.Core.Constants;
using Altinn.App.Core.Features;
using Altinn.App.Core.Features.Process;
using Altinn.App.Core.Models;
using Altinn.Platform.Storage.Interface.Models;
using KS.Fiks.Arkiv.Models.V1.Arkivering.Arkivmeldingkvittering;
using KS.Fiks.Arkiv.Models.V1.Feilmelding;
using KS.Fiks.Arkiv.Models.V1.Meldingstyper;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Altinn.App.Clients.Fiks.FiksArkiv;

/// <summary>Archives the instance in a Fiks Arkiv endpoint and waits for the answer.</summary>
/// <remarks>
/// The archive answers asynchronously and more than once, so the task waits on a <em>reply address</em> rather than
/// polling; each delivered message runs the reply handler as its own durable unit of work.
/// The app's <see cref="IFiksArkivMessageHandler"/>, when one is registered, is called from here —
/// it must not move the process.
/// </remarks>
internal sealed class FiksArkivServiceTask : IServiceTask
{
    private readonly ILogger<FiksArkivServiceTask> _logger;
    private readonly IFiksArkivMessageSender _fiksArkivMessageSender;
    private readonly AppImplementationFactory _appImplementationFactory;
    private readonly FiksArkivSettings _fiksArkivSettings;

    /// <summary>
    /// How long the reply address accepts the archive's answers.
    /// </summary>
    // The archive answers within minutes when it is up. After a day without a receipt, failing the task so someone
    // looks beats leaving the instance waiting.
    internal static readonly TimeSpan ArchiveReplyTimeout = TimeSpan.FromDays(1);

    public string Type => AltinnTaskTypes.FiksArkiv;

    public FiksArkivServiceTask(
        IFiksArkivMessageSender fiksArkivMessageSender,
        AppImplementationFactory appImplementationFactory,
        IOptions<FiksArkivSettings> fiksArkivSettings,
        ILogger<FiksArkivServiceTask> logger
    )
    {
        _fiksArkivMessageSender = fiksArkivMessageSender;
        _appImplementationFactory = appImplementationFactory;
        _fiksArkivSettings = fiksArkivSettings.Value;
        _logger = logger;
    }

    /// <inheritdoc />
    /// <remarks>
    /// One external stage: the send hands the record to Fiks IO once per pass, however many messages come back,
    /// and the archive answers more than once — an acknowledgement, then a receipt.
    /// </remarks>
    public void DefineExecute(PipelineBuilder.ServiceTask pipeline) =>
        pipeline.ExternalStage(
            SendToArchive,
            HandleArchiveReply,
            timeout: ArchiveReplyTimeout,
            onTimeout: HandleArchiveTimeout
        );

    private async Task<ServiceTaskResult> SendToArchive(StageContext context, ReplyAddress replyAddress)
    {
        // Two identities. klientMeldingId is the step id, the same on every attempt, which is how the Fiks
        // protocol lets the archive recognize a repeated send. It is no guarantee: Fiks IO delivers every
        // send, and whether a repeat is archived twice is up to the archive system.
        // klientKorrelasjonsId is echoed on every reply, so it must be the reply address. Swapping them fails
        // silently — the send succeeds and no answer is routable.
        Guid sendersReference = context.StepId;
        if (sendersReference == Guid.Empty)
        {
            _logger.LogError(
                "FiksArkivServiceTask cannot send to the archive: the workflow engine did not supply a step id, so "
                    + "there is no retry-stable Fiks client message ID to send with."
            );
            return ServiceTaskResult.FailedPermanent(
                "The workflow engine did not supply a step id, so there is no retry-stable Fiks client message ID to send with."
            );
        }

        try
        {
            Instance instance = context.InstanceDataMutator.Instance;
            string taskId = instance.Process.CurrentTask.ElementId;
            var instanceIdentifier = new InstanceIdentifier(instance);

            _logger.LogInformation(
                "FiksArkivServiceTask is sending the archive record for instance "
                    + "{altinn.instance.owner.party.id}/{altinn.instance.guid} and task {altinn.process.task.id}",
                instanceIdentifier.InstanceOwnerPartyId,
                instanceIdentifier.InstanceGuid,
                taskId
            );

            var response = await _fiksArkivMessageSender.GenerateAndSendMessage(
                taskId,
                FiksArkivConstants.MessageTypes.CreateArchiveRecord,
                sendersReference,
                replyAddress.Id,
                context.ExecutionReferenceTime,
                context.InstanceDataMutator,
                context.CancellationToken
            );

            _logger.LogInformation(
                "FiksArkivServiceTask sent the archive record for instance "
                    + "{altinn.instance.owner.party.id}/{altinn.instance.guid} as Fiks IO message {messaging.message.id}",
                instanceIdentifier.InstanceOwnerPartyId,
                instanceIdentifier.InstanceGuid,
                response.MessageId
            );

            return ServiceTaskResult.Completed();
        }
        catch (OperationCanceledException e) when (context.CancellationToken.IsCancellationRequested)
        {
            // Never the end of the task: it is not known whether the shipment left, so the reply address must
            // stay open for the answer a departed shipment would get.
            _logger.LogWarning(e, "Sending to Fiks Arkiv was cut off before it finished");
            return ServiceTaskResult.FailedRetryable(
                "Sending the archive record was cut off at this attempt's execution deadline before Fiks IO "
                    + $"answered, so it is not known whether the shipment left: {e.Message}"
            );
        }
        catch (Exception e) when (FiksIOSendFailure.IsCredentialsRefused(e))
        {
            // Deterministic but app-level: no citizen action helps, so errorHandling is not consulted. A
            // failure rather than the end of the task, deliberately: the reply address stays open, so an operator
            // who fixes the credentials and resumes re-runs the send with the same address, and its answers
            // arrive as usual.
            _logger.LogError(
                e,
                "The archive record can not be sent: Fiks IO refused the app's integration credentials"
            );
            return ServiceTaskResult.FailedPermanent(
                "The archive record can not be sent: Fiks IO refused the app's integration credentials. "
                    + $"Retrying cannot succeed; fix the credentials and resume the workflow. {e.Message}"
            );
        }
        catch (Exception e) when (FiksIOSendFailure.IsRecipientNotFound(e))
        {
            // Deterministic and case-level — the recipient account comes from the instance's own data, so
            // this send fails identically every time and the archiving cannot succeed: the same verdict an
            // archive rejection gets, ending the task down the same errorHandling path.
            _logger.LogError(e, "The archive record can not be sent: the recipient's Fiks account was not found");

            return ServiceTaskResult.EndTask(action: ErrorAction());
        }
        catch (Exception e)
        {
            // Transient or unknown: retried, and a retry budget that runs out fails the task — never the
            // errorHandling path, which is reserved for an archiving that cannot succeed. Retried, so a warning.
            _logger.LogWarning(e, "Sending to Fiks Arkiv failed and will be retried");
            return ServiceTaskResult.FailedRetryable(e.Message);
        }
    }

    /// <summary>
    /// The reply address closed without the archive confirming the record: its timeout ran out, or an operator
    /// closed it.
    /// </summary>
    private Task<ServiceTaskResult> HandleArchiveTimeout(StageContext context) =>
        Task.FromResult(
            ServiceTaskResult.FailedPermanent(
                "The archive never confirmed the record. The archive record was handed to Fiks IO, and the reply "
                    + "address closed before a receipt arrived. The record may still be archived — the messages "
                    + "that did arrive show whether the archive acknowledged it — so manual follow-up is required."
            )
        );

    private async Task<ServiceTaskReplyResult> HandleArchiveReply(StageContext context, ServiceTaskReply reply)
    {
        if (ReadForwardedMessage(reply) is not { } message)
        {
            return ServiceTaskResult.FailedPermanent(
                $"The message delivered under id '{reply.IdempotencyKey}' could not be read as a Fiks Arkiv "
                    + "message. Delivering it again produces the same result; manual follow-up is required."
            );
        }

        _logger.LogInformation(
            "Processing Fiks Arkiv message {altinn.fiks.message.type}:{messaging.message.id} with "
                + "{altinn.fiks.message.payloads.count} payload(s)",
            message.MessageType,
            message.MessageId,
            message.Payloads.Count
        );

        if (await InvokeMessageHandler(context, message) is { } handlerFailure)
            return handlerFailure;

        if (message.IsError)
        {
            return HandleArchiveError(message);
        }

        if (message.IsReceipt)
        {
            return HandleArchiveReceipt(context, message);
        }

        if (message.IsAcknowledgement)
        {
            _logger.LogInformation(
                "The archive has received the record (message {altinn.fiks.message.type}:{messaging.message.id}). "
                    + "Awaiting its receipt.",
                message.MessageType,
                message.MessageId
            );
        }
        else
        {
            _logger.LogWarning(
                "Fiks Arkiv message {altinn.fiks.message.type}:{messaging.message.id} is not a type this task models, "
                    + "so it cannot end "
                    + "the archiving. Awaiting the receipt.",
                message.MessageType,
                message.MessageId
            );
        }

        return ServiceTaskReplyResult.AwaitNextReply();
    }

    /// <summary>
    /// Returns <c>null</c> when the task's own decision should follow. A throw is retryable: the message is
    /// frozen at its position, so the next attempt hands it to the same handler.
    /// </summary>
    private async Task<ServiceTaskResult?> InvokeMessageHandler(StageContext context, FiksArkivReceivedMessage message)
    {
        IFiksArkivMessageHandler? handler = _appImplementationFactory.Get<IFiksArkivMessageHandler>();
        if (handler is null)
            return null;

        try
        {
            await handler.HandleMessage(message, context);
            return null;
        }
        catch (Exception e)
        {
            // Retried, so a warning.
            _logger.LogWarning(
                e,
                "The app's IFiksArkivMessageHandler failed on Fiks Arkiv message "
                    + "{altinn.fiks.message.type}:{messaging.message.id} and will be retried",
                message.MessageType,
                message.MessageId
            );

            return ServiceTaskResult.FailedRetryable(
                $"The app's {nameof(IFiksArkivMessageHandler)} failed on Fiks Arkiv message {message.MessageId}, "
                    + $"so the archive's answer has not been fully handled: {e.Message}"
            );
        }
    }

    private ServiceTaskResult HandleArchiveError(FiksArkivReceivedMessage message)
    {
        _logger.LogError(
            "Fiks Arkiv message {altinn.fiks.message.type}:{messaging.message.id} is an error response with "
                + "{altinn.fiks.message.payloads.count} payload(s)",
            message.MessageType,
            message.MessageId,
            message.Payloads.Count
        );

        // The archive will not answer differently if asked again, so the task ends down the errorHandling path:
        // the process moves on with the configured action, `reject` by default, and the exclusive gateway the
        // startup check requires after the task is what routes it.
        return ServiceTaskResult.EndTask(action: ErrorAction());
    }

    /// <summary>
    /// The action an archiving that cannot succeed moves the process on with. An omitted
    /// <c>errorHandling</c> block and one without an action both mean <c>reject</c>.
    /// </summary>
    private string ErrorAction() =>
        _fiksArkivSettings.ErrorHandling?.GetActionOrDefault() ?? FiksArkivErrorHandlingSettings.DefaultAction;

    private ServiceTaskResult HandleArchiveReceipt(StageContext context, FiksArkivReceivedMessage message)
    {
        if (message.Payloads.OfType<FiksArkivReceivedMessagePayload.Receipt>().FirstOrDefault() is not { } receipt)
        {
            // A failure rather than warn-and-advance: the confirmation record is the artifact this task exists to
            // produce.
            _logger.LogError(
                "No readable receipt payload found in Fiks Arkiv message "
                    + "{altinn.fiks.message.type}:{messaging.message.id} with {altinn.fiks.message.payloads.count} payload(s)",
                message.MessageType,
                message.MessageId,
                message.Payloads.Count
            );

            return ServiceTaskResult.FailedPermanent(
                $"The archive sent its receipt (message {message.MessageId}) but it could not be read as an "
                    + "archive receipt, so there is no confirmation record to store. The record is most likely "
                    + "archived; manual follow-up is required to confirm it."
            );
        }

        SaveArchiveReceipt(context, receipt);

        return ServiceTaskResult.EndTask(action: _fiksArkivSettings.SuccessHandling?.GetActionOrDefault());
    }

    /// <summary>
    /// Removing every element the configured (data type, filename) pair owns first is what makes a redelivered
    /// message harmless without recognizing it.
    /// </summary>
    private void SaveArchiveReceipt(StageContext context, FiksArkivReceivedMessagePayload.Receipt receipt)
    {
        ArgumentNullException.ThrowIfNull(_fiksArkivSettings.Receipt);
        FiksArkivDataTypeSettings settings = _fiksArkivSettings.Receipt.ConfirmationRecord;
        IInstanceDataMutator dataMutator = context.InstanceDataMutator;
        string filename = settings.GetFilenameOrDefault();

        foreach (DataElement existing in dataMutator.RemoveDataElementsFor(settings))
        {
            _logger.LogInformation(
                "Removing existing data element {altinn.data.guid} of type {altinn.data.type} from unit of work",
                existing.Id,
                settings.DataType
            );
        }

        _logger.LogInformation("Staging archive receipt as data type {altinn.data.type}", settings.DataType);
        dataMutator.AddBinaryDataElement(
            settings.DataType,
            FiksArkivConstants.RecordContentType,
            filename,
            receipt.Details.SerializeXml(),
            generatedFromTask: dataMutator.Instance.Process?.CurrentTask?.ElementId
        );
    }

    /// <summary>The body is verified round-tripped but originated outside, so it is read defensively.</summary>
    private FiksArkivReceivedMessage? ReadForwardedMessage(ServiceTaskReply reply)
    {
        StoredFiksArkivMessage? stored;
        try
        {
            stored = JsonSerializer.Deserialize<StoredFiksArkivMessage>(reply.Payload);
        }
        catch (Exception e)
        {
            _logger.LogError(
                e,
                "Error deserializing the Fiks Arkiv message delivered under id {messaging.message.id}",
                reply.IdempotencyKey
            );
            return null;
        }

        if (stored is null)
            return null;

        return new FiksArkivReceivedMessage
        {
            MessageId = stored.MessageId,
            MessageType = stored.MessageType,
            SendersReference = stored.SendersReference,
            InReplyToMessage = stored.InReplyToMessage,
            Sender = stored.Sender,
            Recipient = stored.Recipient,
            Payloads =
            [
                .. stored.Payloads?.Select(x => ParseMessagePayload(x.Filename, x.Content, stored.MessageType)) ?? [],
            ],
        };
    }

    private FiksArkivReceivedMessagePayload ParseMessagePayload(string filename, string payload, string messageType)
    {
        try
        {
            object? deserializedPayload = messageType switch
            {
                FiksArkivMeldingtype.ArkivmeldingOpprettKvittering => payload.DeserializeXml<ArkivmeldingKvittering>()
                    ?? throw new FiksArkivException($"Error deserializing {nameof(ArkivmeldingKvittering)} data"),
                FiksArkivMeldingtype.Ikkefunnet => payload.DeserializeXml<Ikkefunnet>()
                    ?? throw new FiksArkivException($"Error deserializing {nameof(Ikkefunnet)} data"),
                FiksArkivMeldingtype.Serverfeil => payload.DeserializeXml<Serverfeil>()
                    ?? throw new FiksArkivException($"Error deserializing {nameof(Serverfeil)} data"),
                FiksArkivMeldingtype.Ugyldigforespørsel => payload.DeserializeXml<Ugyldigforespoersel>()
                    ?? throw new FiksArkivException($"Error deserializing {nameof(Ugyldigforespoersel)} data"),
                _ => null,
            };

            return FiksArkivReceivedMessagePayload.Create(filename, payload, deserializedPayload);
        }
        catch (FiksArkivException e)
        {
            // Handled: the payload is kept as unknown, and a receipt that can't be read fails the task later.
            _logger.LogWarning(
                e,
                "Could not read a Fiks Arkiv payload of message type {altinn.fiks.message.type}",
                messageType
            );
        }
        catch (Exception e)
        {
            _logger.LogWarning(
                e,
                "Could not deserialize a Fiks Arkiv payload of message type {altinn.fiks.message.type}",
                messageType
            );
        }

        return new FiksArkivReceivedMessagePayload.Unknown(filename, payload);
    }
}
