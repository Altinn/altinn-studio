using System.Diagnostics;
using System.Text.Json;
using Altinn.App.Core.Configuration;
using Altinn.App.Core.Constants;
using Altinn.App.Core.EFormidling.Configuration;
using Altinn.App.Core.EFormidling.Interface;
using Altinn.App.Core.EFormidling.Models;
using Altinn.App.Core.EFormidling.Models.SBD;
using Altinn.App.Core.Features;
using Altinn.App.Core.Helpers;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Internal.Process.Elements.AltinnExtensionProperties;
using Altinn.App.Core.Models;
using Altinn.Platform.Storage.Interface.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Immutable = Altinn.App.Core.Models.Immutable;

namespace Altinn.App.Core.EFormidling.Implementation;

/// <summary>
/// Default implementation of <see cref="Altinn.App.Core.EFormidling.Interface.IEFormidlingService"/>,
/// registered by <c>AddEFormidling()</c>. An app replaces it by implementing the interface,
/// not by deriving from or wrapping this class — which is why it is internal.
/// </summary>
internal sealed class DefaultEFormidlingService : IEFormidlingService
{
    /// <summary>
    /// How long the integrasjonspunkt lets the shipment live: it reads this from the SBD's
    /// <c>expectedResponseDateTime</c> and marks the message <c>levetid_utlopt</c> once it passes. Its
    /// own 24-hour default applies only when the field is absent, which the frozen client model does not
    /// allow. Long-standing value, kept deliberately; the service task's delivery wait is sized to
    /// outlast it so an expired shipment fails with the integrasjonspunkt's verdict rather than ours.
    /// </summary>
    private static readonly TimeSpan _shipmentLifetime = TimeSpan.FromHours(2);

    private readonly ILogger<DefaultEFormidlingService> _logger;
    private readonly AppSettings? _appSettings;
    private readonly IEFormidlingClient? _eFormidlingClient;
    private readonly IAppFiles _appFiles;
    private readonly AppImplementationFactory _appImplementationFactory;
    private readonly EFormidlingClientSettings? _clientSettings;

    /// <summary>
    /// Initializes a new instance of the <see cref="DefaultEFormidlingService"/> class.
    /// </summary>
    public DefaultEFormidlingService(
        ILogger<DefaultEFormidlingService> logger,
        IAppFiles appFiles,
        IServiceProvider sp,
        IOptions<AppSettings>? appSettings = null,
        IEFormidlingClient? eFormidlingClient = null,
        IOptions<EFormidlingClientSettings>? clientSettings = null
    )
    {
        _logger = logger;
        _appSettings = appSettings?.Value;
        _eFormidlingClient = eFormidlingClient;
        _appFiles = appFiles;
        _appImplementationFactory = sp.GetRequiredService<AppImplementationFactory>();
        _clientSettings = clientSettings?.Value;
    }

    // Custom IEFormidlingService implementations create their own shipments. Only the built-in service
    // requires these registrations.
    internal IEnumerable<string> ValidateConfiguration(HostingEnvironment environment)
    {
        if (_appImplementationFactory.Get<IEFormidlingMetadata>() is null)
        {
            yield return $"eFormidling is enabled for this environment ({environment}), but no "
                + $"{nameof(IEFormidlingMetadata)} is registered. Complete the registration with "
                + "AddEFormidling().WithMetadata<T>(), or disable the task with <altinn:disabled>.";
        }

        if (string.IsNullOrWhiteSpace(_clientSettings?.BaseUrl))
        {
            yield return $"eFormidling is enabled for this environment ({environment}), but "
                + $"{nameof(EFormidlingClientSettings)}.{nameof(EFormidlingClientSettings.BaseUrl)} is not "
                + "set. Add it to the EFormidlingClientSettings configuration section, or supply it with "
                + "AddEFormidling().WithMetadata<T>().WithConfig(...).";
        }
    }

    /// <inheritdoc />
    public async Task SendEFormidlingShipment(
        IInstanceDataAccessor dataAccessor,
        ValidAltinnEFormidlingConfiguration configuration,
        CancellationToken cancellationToken = default
    )
    {
        var metadata = _appImplementationFactory.Get<IEFormidlingMetadata>();
        if (_eFormidlingClient == null || metadata == null || _appSettings == null)
        {
            throw new EntryPointNotFoundException(
                "eFormidling support has not been correctly configured. Register it with "
                    + "services.AddEFormidling().WithMetadata<T>(), naming the IEFormidlingMetadata "
                    + "implementation that generates your arkivmelding."
            );
        }

        Instance instance = dataAccessor.Instance;
        InstanceIdentifier instanceIdentifier = new(instance);
        string instanceGuid = instance.Id.Split("/")[1];

        StandardBusinessDocument sbd = await ConstructStandardBusinessDocument(
            instanceGuid,
            configuration,
            dataAccessor
        );

        // The message id is the instance guid, so a retry of a send that already reached the
        // integrasjonspunkt fails with MessageAlreadyExistsException on create. Instead of leaving
        // the instance permanently stuck (the retry can never use a fresh id), resume the existing
        // message: skip everything if it already left the outbox, otherwise finish the upload/send
        // steps the earlier attempt did not complete.
        //
        // A resume sends again even if the earlier attempt's send was accepted. The integrasjonspunkt
        // only queues a send and reports the message as created until its worker has sent it, so a
        // resume in that window cannot tell. Not sending would risk a message that never leaves.
        // From v4.2.5 the integrasjonspunkt drops a queued copy of a message it has already sent. An
        // older one finds the message's files gone and ends the copy as FEIL although the message
        // was delivered, which EFormidlingStatusReader reads as failed until LEVERT arrives.
        bool resumingExistingMessage = false;

        // Safe to abandon mid-shipment, for the same reason: a created-but-unsent message is exactly
        // what the recovery above resumes.
        try
        {
            await _eFormidlingClient.CreateMessage(sbd, cancellationToken);
        }
        catch (PlatformHttpException e) when (IsMessageAlreadyExistsError(e))
        {
            Statuses statuses = await _eFormidlingClient.GetMessageStatusById(instanceGuid, cancellationToken);
            if (EFormidlingStatusReader.HasLeftOutbox(statuses))
            {
                _logger.LogInformation(
                    "eFormidling message for instance {altinn.instance.owner.party.id}/{altinn.instance.guid} already exists and has been sent; treating as an idempotent retry.",
                    instanceIdentifier.InstanceOwnerPartyId,
                    instanceIdentifier.InstanceGuid
                );
                return;
            }

            ThrowIfMessageFailed(statuses, instanceGuid);

            _logger.LogInformation(
                "eFormidling message for instance {altinn.instance.owner.party.id}/{altinn.instance.guid} already exists but has not been sent; resuming attachment upload and send.",
                instanceIdentifier.InstanceOwnerPartyId,
                instanceIdentifier.InstanceGuid
            );
            resumingExistingMessage = true;
        }

        cancellationToken.ThrowIfCancellationRequested();
        (string metadataFilename, Stream stream) = await metadata.GenerateEFormidlingMetadata(dataAccessor);

        await using (stream)
        {
            try
            {
                await _eFormidlingClient.UploadAttachment(stream, instanceGuid, metadataFilename, cancellationToken);
            }
            catch (PlatformHttpException e) when (resumingExistingMessage && IsDuplicateFilenameError(e))
            {
                _logger.LogInformation(
                    "eFormidling metadata for instance {altinn.instance.owner.party.id}/{altinn.instance.guid} was already uploaded by an earlier attempt.",
                    instanceIdentifier.InstanceOwnerPartyId,
                    instanceIdentifier.InstanceGuid
                );
            }
        }

        await SendInstanceData(
            dataAccessor,
            metadataFilename,
            configuration,
            resumingExistingMessage,
            cancellationToken
        );

        await _eFormidlingClient.SendMessage(instanceGuid, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<EFormidlingShipmentStatus> GetEFormidlingShipmentStatus(
        IInstanceDataAccessor dataAccessor,
        ValidAltinnEFormidlingConfiguration configuration,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(_eFormidlingClient);

        InstanceIdentifier instanceIdentifier = new(dataAccessor.Instance);
        string instanceGuid = dataAccessor.Instance.Id.Split("/")[1];

        Statuses statuses = await _eFormidlingClient.GetMessageStatusById(instanceGuid, cancellationToken);
        EFormidlingShipmentStatus status = EFormidlingStatusReader.Classify(statuses);

        _logger.LogInformation(
            "eFormidling message for instance {altinn.instance.owner.party.id}/{altinn.instance.guid} is {altinn.eformidling.delivery_state} with status {altinn.eformidling.status}. Reported statuses: {altinn.eformidling.reported_statuses}.",
            instanceIdentifier.InstanceOwnerPartyId,
            instanceIdentifier.InstanceGuid,
            status.State.ToString().ToLowerInvariant(),
            status.Status,
            string.Join(",", statuses.Content?.Select(s => s.Status) ?? [])
        );

        return status;
    }

    private async Task<StandardBusinessDocument> ConstructStandardBusinessDocument(
        string instanceGuid,
        ValidAltinnEFormidlingConfiguration config,
        IInstanceDataAccessor dataAccessor
    )
    {
        if (_appSettings is null)
        {
            throw new Exception("AppSettings not initialized");
        }

        DateTime completedTime = DateTime.UtcNow;

        Sender digdirSender = new Sender
        {
            Identifier = new Identifier
            {
                // 0192 prefix for all Norwegian organizations.
                Value = $"0192:{_appSettings.EFormidlingSender}",
                Authority = "iso6523-actorid-upis",
            },
        };

        var eFormidlingReceivers = _appImplementationFactory.GetRequired<IEFormidlingReceivers>();
        List<Receiver> receivers = await eFormidlingReceivers.GetEFormidlingReceivers(dataAccessor, config.Receiver);

        Scope scope = new Scope
        {
            Identifier = config.Process,
            InstanceIdentifier = Guid.NewGuid().ToString(),
            Type = "ConversationId",
            ScopeInformation = new List<ScopeInformation>
            {
                new ScopeInformation { ExpectedResponseDateTime = completedTime.Add(_shipmentLifetime) },
            },
        };

        BusinessScope businessScope = new BusinessScope { Scope = new List<Scope> { scope } };

        DocumentIdentification documentIdentification = new DocumentIdentification
        {
            InstanceIdentifier = instanceGuid,
            Standard = config.Standard,
            TypeVersion = config.TypeVersion,
            CreationDateAndTime = completedTime,
            Type = config.Type,
        };

        StandardBusinessDocumentHeader sbdHeader = new StandardBusinessDocumentHeader
        {
            HeaderVersion = "1.0",
            BusinessScope = businessScope,
            DocumentIdentification = documentIdentification,
            Receiver = receivers,
            Sender = new List<Sender> { digdirSender },
        };

        StandardBusinessDocument sbd = new StandardBusinessDocument
        {
            StandardBusinessDocumentHeader = sbdHeader,
            Arkivmelding = new ArkivmeldingMetadata { Sikkerhetsnivaa = config.SecurityLevel },
        };

        if (!string.IsNullOrEmpty(config.DpfShipmentType))
        {
            sbd.Arkivmelding.Dpf = new() { ForsendelsesType = config.DpfShipmentType };
        }

        return sbd;
    }

    /// <summary>
    /// Identifies the integrasjonspunkt's duplicate-message error from the captured response body.
    /// </summary>
    internal static bool IsMessageAlreadyExistsError(PlatformHttpException exception) =>
        IsIntegrasjonspunktError(exception, "MessageAlreadyExistsException");

    /// <summary>
    /// Identifies the integrasjonspunkt's refusal of an upload whose filename the message already has. It
    /// stores a file before it records the filename, so the refusal means an earlier upload of that file
    /// completed.
    /// </summary>
    internal static bool IsDuplicateFilenameError(PlatformHttpException exception) =>
        IsIntegrasjonspunktError(exception, "DuplicateFilenameException");

    /// <remarks>
    /// The body is normally a JSON object naming the Java exception in an <c>exception</c> field, and that field
    /// then decides. The substring match covers a body without that field, such as one that is not JSON or one
    /// the snapshot truncated.
    /// </remarks>
    private static bool IsIntegrasjonspunktError(PlatformHttpException exception, string exceptionName)
    {
        string body = exception.Response.Content;
        if (string.IsNullOrEmpty(body))
        {
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(body);
            if (
                document.RootElement.ValueKind is JsonValueKind.Object
                && document.RootElement.TryGetProperty("exception", out JsonElement reportedException)
            )
            {
                return reportedException.ValueKind is JsonValueKind.String
                    && reportedException.GetString() == $"no.difi.meldingsutveksling.exceptions.{exceptionName}";
            }
        }
        catch (JsonException)
        {
            // Not a JSON body - fall through to the substring match.
        }

        return body.Contains(exceptionName, StringComparison.Ordinal);
    }

    private static void ThrowIfMessageFailed(Statuses statuses, string messageId)
    {
        if (EFormidlingStatusReader.Classify(statuses) is { State: EFormidlingDeliveryState.Failed } failed)
        {
            throw new EformidlingDeliveryException(
                $"The existing eFormidling message {messageId} has failed with status '{failed.Status}' "
                    + $"({failed.Description}) and its message id cannot be reused. Manual follow-up is required."
            );
        }
    }

    /// <param name="dataAccessor">Reads the shipped instance and its data element content from the current unit of work.</param>
    /// <param name="eformidlingMetadataFilename">Filename already claimed by the metadata document.</param>
    /// <param name="config">The validated eFormidling configuration for the task.</param>
    /// <param name="resumingExistingMessage">
    /// Set when resuming a message created by an earlier attempt. The integrasjonspunkt refuses an
    /// attachment that attempt already uploaded, and only that refusal is passed over: any other
    /// upload failure fails the shipment, so the message is never sent with an attachment missing.
    /// </param>
    /// <param name="cancellationToken">Checked before each attachment; see the caller's remarks on why abandoning here is safe.</param>
    private async Task SendInstanceData(
        IInstanceDataAccessor dataAccessor,
        string eformidlingMetadataFilename,
        ValidAltinnEFormidlingConfiguration config,
        bool resumingExistingMessage = false,
        CancellationToken cancellationToken = default
    )
    {
        Immutable.ApplicationMetadata applicationMetadata = _appFiles.ApplicationMetadata;

        Instance instance = dataAccessor.Instance;
        InstanceIdentifier instanceIdentifier = new(instance);
        Guid instanceGuid = instanceIdentifier.InstanceGuid;

        // Keep track of already used file names to ensure they are unique. eFormidling does not allow duplicate filenames.
        HashSet<string> usedFileNames = [eformidlingMetadataFilename];

        List<string> dataTypeIds = [.. applicationMetadata.DataTypes.Keys];

        foreach (DataElement dataElement in instance.Data.OrderBy(x => x.Created))
        {
            // The loop worth cancelling: a shipment with many attachments can outlive the step's
            // execution deadline, and each upload is another call the engine is no longer waiting for.
            cancellationToken.ThrowIfCancellationRequested();

            if (!config.DataTypes.Contains(dataElement.DataType))
            {
                continue;
            }

            Immutable.DataType dataType =
                applicationMetadata.DataTypes.GetValueOrDefault(dataElement.DataType)
                ?? throw new InvalidOperationException(
                    $"DataType {dataElement.DataType} not found in application metadata"
                );

            bool hasAppLogic = dataType.AppLogic?.ClassRef is not null;

            string uniqueFileName = GetUniqueFileName(
                dataElement.Filename,
                dataElement.DataType,
                hasAppLogic,
                dataTypeIds,
                usedFileNames
            );
            usedFileNames.Add(uniqueFileName);

            using Stream stream = new MemoryStream(
                (await dataAccessor.GetBinaryData(dataElement)).ToArray(),
                writable: false
            );

            Debug.Assert(_eFormidlingClient is not null, "This is validated before use");
            try
            {
                await _eFormidlingClient.UploadAttachment(
                    stream,
                    instanceGuid.ToString(),
                    uniqueFileName,
                    cancellationToken
                );
            }
            catch (PlatformHttpException e) when (resumingExistingMessage && IsDuplicateFilenameError(e))
            {
                _logger.LogInformation(
                    "eFormidling attachment {altinn.data.guid} of instance {altinn.instance.owner.party.id}/{altinn.instance.guid} was already uploaded by an earlier attempt.",
                    dataElement.Id,
                    instanceIdentifier.InstanceOwnerPartyId,
                    instanceIdentifier.InstanceGuid
                );
            }
        }
    }

    internal static string GetUniqueFileName(
        string? fileName,
        string dataTypeId,
        bool hasAppLogic,
        List<string> dataTypeIds,
        HashSet<string> usedFileNames
    )
    {
        if (hasAppLogic)
        {
            // Data types with classRef should get filename based on DataType.
            fileName = $"{dataTypeId}.xml";
        }
        else if (string.IsNullOrWhiteSpace(fileName))
        {
            // If no filename is set, default to DataType.
            fileName = dataTypeId;
        }
        else if (
            !dataTypeIds.TrueForAll(id =>
                id == dataTypeId || !fileName.StartsWith(id, StringComparison.OrdinalIgnoreCase)
            )
        )
        {
            // If the file starts with another data types id, prepend the current data type id to avoid stealing the counter-less filename from the AppLogic data element.
            fileName = $"{dataTypeId}-{fileName}";
        }
        string name = Path.GetFileNameWithoutExtension(fileName);
        string extension = Path.GetExtension(fileName);

        // Handle the case where there's no extension.
        string uniqueFileName = string.IsNullOrEmpty(extension) ? name : $"{name}{extension}";
        var counter = 1;

        // Generate unique file name.
        while (usedFileNames.Contains(uniqueFileName))
        {
            uniqueFileName = string.IsNullOrEmpty(extension) ? $"{name}-{counter}" : $"{name}-{counter}{extension}";
            counter++;
        }

        return uniqueFileName;
    }
}
