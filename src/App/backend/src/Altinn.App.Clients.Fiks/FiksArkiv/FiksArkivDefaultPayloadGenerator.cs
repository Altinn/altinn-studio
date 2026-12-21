using Altinn.App.Clients.Fiks.Constants;
using Altinn.App.Clients.Fiks.Exceptions;
using Altinn.App.Clients.Fiks.Extensions;
using Altinn.App.Clients.Fiks.FiksArkiv.Models;
using Altinn.App.Clients.Fiks.FiksIO.Models;
using Altinn.App.Core.Features;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Internal.AppModel;
using Altinn.App.Core.Internal.Process.Elements;
using Altinn.App.Core.Models;
using Altinn.Platform.Storage.Interface.Models;
using KS.Fiks.Arkiv.Models.V1.Arkivering.Arkivmelding;
using KS.Fiks.Arkiv.Models.V1.Kodelister;
using KS.Fiks.Arkiv.Models.V1.Metadatakatalog;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Kode = KS.Fiks.Arkiv.Models.V1.Kodelister.Kode;

namespace Altinn.App.Clients.Fiks.FiksArkiv;

internal sealed class FiksArkivDefaultPayloadGenerator : IFiksArkivPayloadGenerator
{
    private readonly IAppMetadata _appMetadata;
    private readonly ILogger<FiksArkivDefaultPayloadGenerator> _logger;
    private readonly IHostEnvironment _hostEnvironment;
    private readonly IFiksArkivConfigResolver _fiksArkivConfigResolver;
    private readonly FiksArkivSettings _fiksArkivSettings;
    private readonly IAppModel _appModelResolver;

    private bool _indentXmlSerialization => !_hostEnvironment.IsProduction();

    public FiksArkivDefaultPayloadGenerator(
        IAppMetadata appMetadata,
        ILogger<FiksArkivDefaultPayloadGenerator> logger,
        IHostEnvironment hostEnvironment,
        IFiksArkivConfigResolver fiksArkivConfigResolver,
        IAppModel appModelResolver,
        IOptions<FiksArkivSettings> fiksArkivSettings
    )
    {
        _appMetadata = appMetadata;
        _logger = logger;
        _hostEnvironment = hostEnvironment;
        _fiksArkivConfigResolver = fiksArkivConfigResolver;
        _appModelResolver = appModelResolver;
        _fiksArkivSettings = fiksArkivSettings.Value;
    }

    /// <inheritdoc />
    public async Task<IEnumerable<FiksIOMessagePayload>> GeneratePayload(
        string taskId,
        FiksArkivRecipient recipient,
        string messageType,
        DateTimeOffset executionReferenceTime,
        IInstanceDataAccessor dataAccessor,
        CancellationToken cancellationToken = default
    )
    {
        if (messageType != FiksArkivConstants.MessageTypes.CreateArchiveRecord)
            throw new FiksArkivException(
                $"Unsupported message type: {messageType}. {nameof(FiksArkivDefaultPayloadGenerator)} can only handle {FiksArkivConstants.MessageTypes.CreateArchiveRecord} requests."
            );

        // Every generated date derives from the one retry-stable reference time the workflow engine supplies, so a
        // retried step reproduces the exact same archive record. It is normalized to UTC so the arkivmelding carries
        // unambiguous, offset-qualified timestamps regardless of the offset the caller used.
        DateTimeOffset referenceTime = executionReferenceTime.ToUniversalTime();
        var instance = dataAccessor.Instance;
        var appMetadata = _appMetadata.ApplicationMetadata;
        var documentCreator = appMetadata.AppIdentifier.Org;
        var archiveDocuments = await GetArchiveDocuments(dataAccessor, cancellationToken);
        var defaultDocumentTitle = await _fiksArkivConfigResolver.GetApplicationTitle(cancellationToken);
        var documentMetadata = await _fiksArkivConfigResolver.GetArchiveDocumentMetadata(
            dataAccessor,
            cancellationToken
        );
        var recipientParty = _fiksArkivConfigResolver.GetRecipientParty(instance, recipient);
        var instanceOwnerParty = await _fiksArkivConfigResolver.GetInstanceOwnerParty(instance, cancellationToken);
        var caseFileClassifications = await _fiksArkivConfigResolver.GetCaseFileClassifications(
            instance,
            cancellationToken
        );

        var caseFile = new Saksmappe
        {
            Tittel = documentMetadata?.CaseFileTitle ?? defaultDocumentTitle,
            OffentligTittel = documentMetadata?.CaseFileTitle ?? defaultDocumentTitle,
            AdministrativEnhet = new AdministrativEnhet
            {
                Navn = documentMetadata?.CaseFileAdministrativeUnit ?? documentCreator,
            },
            Saksaar = referenceTime.Year,
            Saksdato = referenceTime.UtcDateTime,
            ReferanseEksternNoekkel = new EksternNoekkel
            {
                Fagsystem = appMetadata.AppIdentifier.ToString(),
                Noekkel = documentMetadata?.CaseFileId ?? instance.Id,
            },
        };

        foreach (var classification in caseFileClassifications)
        {
            caseFile.Klassifikasjon.Add(classification);
        }

        var journalEntry = new Journalpost
        {
            Journalaar = referenceTime.Year,
            DokumentetsDato = referenceTime.UtcDateTime,
            SendtDato = referenceTime.UtcDateTime,
            Tittel = documentMetadata?.JournalEntryTitle ?? defaultDocumentTitle,
            OffentligTittel = documentMetadata?.JournalEntryTitle ?? defaultDocumentTitle,
            OpprettetAv = documentCreator,
            ArkivertAv = documentCreator,
            Journalstatus = new Journalstatus
            {
                KodeProperty = JournalstatusKoder.Journalfoert.Verdi,
                Beskrivelse = JournalstatusKoder.Journalfoert.Beskrivelse,
            },
            Journalposttype = new Journalposttype
            {
                KodeProperty = JournalposttypeKoder.InngaaendeDokument.Verdi,
                Beskrivelse = JournalposttypeKoder.InngaaendeDokument.Beskrivelse,
            },
            ReferanseForelderMappe = new ReferanseTilMappe
            {
                ReferanseEksternNoekkel = caseFile.ReferanseEksternNoekkel,
            },
            ReferanseEksternNoekkel = caseFile.ReferanseEksternNoekkel,
        };

        // Recipient
        journalEntry.Korrespondansepart.Add(recipientParty);

        // Sender
        if (instanceOwnerParty is not null)
        {
            journalEntry.Korrespondansepart.Add(instanceOwnerParty);
        }

        // Main form data file
        journalEntry.Dokumentbeskrivelse.Add(GetDocumentDescription(archiveDocuments.PrimaryDocument, referenceTime));

        // Attachments
        foreach (var attachment in archiveDocuments.AttachmentDocuments)
        {
            journalEntry.Dokumentbeskrivelse.Add(GetDocumentDescription(attachment, referenceTime));
        }

        // Archive record
        var archiveRecord = new Arkivmelding
        {
            Mappe = caseFile,
            Registrering = journalEntry,
            AntallFiler = journalEntry.Dokumentbeskrivelse.Count,
            System = documentMetadata?.SystemId ?? FiksArkivConstants.AltinnSystemId,
            Regel = documentMetadata?.RuleId,
        };

        var instanceIdentifier = new InstanceIdentifier(instance);
        _logger.LogInformation(
            "Generated archive record of type {altinn.fiks.message.type} with {altinn.fiks.arkiv.documents.count} "
                + "documents for instance {altinn.instance.owner.party.id}/{altinn.instance.guid} and task "
                + "{altinn.process.task.id}",
            FiksArkivConstants.MessageTypes.CreateArchiveRecord,
            archiveRecord.AntallFiler,
            instanceIdentifier.InstanceOwnerPartyId,
            instanceIdentifier.InstanceGuid,
            taskId
        );

        return [archiveRecord.ToPayload(_indentXmlSerialization), .. archiveDocuments.ToPayloads()];
    }

    private async Task<FiksArkivDocuments> GetArchiveDocuments(
        IInstanceDataAccessor dataAccessor,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        var instance = dataAccessor.Instance;
        var primaryDocumentSettings = _fiksArkivConfigResolver.PrimaryDocumentSettings;
        var primaryDataElement = instance.GetRequiredDataElement(primaryDocumentSettings.DataType);
        var primaryDocument = await GetPayload(
            primaryDataElement,
            primaryDocumentSettings.Filename,
            DokumenttypeKoder.Dokument,
            primaryDocumentSettings.Format,
            primaryDocumentSettings.Variant,
            dataAccessor
        );

        List<MessagePayloadWrapper> attachmentDocuments = [];
        foreach (var attachmentSetting in _fiksArkivConfigResolver.AttachmentSettings)
        {
            IReadOnlyList<DataElement> dataElements = [.. instance.GetOptionalDataElements(attachmentSetting.DataType)];

            if (dataElements.Count == 0)
                continue;

            attachmentDocuments.AddRange(
                await Task.WhenAll(
                    dataElements.Select(async x =>
                        await GetPayload(
                            x,
                            attachmentSetting.Filename,
                            DokumenttypeKoder.Vedlegg,
                            attachmentSetting.Format,
                            attachmentSetting.Variant,
                            dataAccessor
                        )
                    )
                )
            );
        }

        return new FiksArkivDocuments(primaryDocument, attachmentDocuments);
    }

    private static async Task<MessagePayloadWrapper> GetPayload(
        DataElement dataElement,
        string? filename,
        Kode fileTypeCode,
        FiksArkivCode? fileFormat,
        FiksArkivCode? fileVariant,
        IInstanceDataAccessor dataAccessor
    )
    {
        string payloadFilename = string.IsNullOrWhiteSpace(filename)
            ? string.IsNullOrWhiteSpace(dataElement.Filename)
                ? $"{dataElement.DataType}{dataElement.GetExtensionForContentType()}"
                : dataElement.Filename
            : filename;

        return new MessagePayloadWrapper(
            new FiksIOMessagePayload(payloadFilename, await dataAccessor.GetBinaryData(dataElement)),
            fileTypeCode,
            fileFormat,
            fileVariant
        );
    }

    private static Dokumentbeskrivelse GetDocumentDescription(
        MessagePayloadWrapper payloadWrapper,
        DateTimeOffset referenceTime
    )
    {
        var documentClassification =
            payloadWrapper.FileTypeCode == DokumenttypeKoder.Dokument
                ? TilknyttetRegistreringSomKoder.Hoveddokument
                : TilknyttetRegistreringSomKoder.Vedlegg;

        var metadata = new Dokumentbeskrivelse
        {
            Dokumenttype = new Dokumenttype
            {
                KodeProperty = payloadWrapper.FileTypeCode.Verdi,
                Beskrivelse = payloadWrapper.FileTypeCode.Beskrivelse,
            },
            Dokumentstatus = new Dokumentstatus
            {
                KodeProperty = DokumentstatusKoder.Ferdig.Verdi,
                Beskrivelse = DokumentstatusKoder.Ferdig.Beskrivelse,
            },
            Tittel = payloadWrapper.Payload.Filename,
            TilknyttetRegistreringSom = new TilknyttetRegistreringSom
            {
                KodeProperty = documentClassification.Verdi,
                Beskrivelse = documentClassification.Beskrivelse,
            },
            OpprettetDato = referenceTime.UtcDateTime,
        };

        metadata.Dokumentobjekt.Add(
            new Dokumentobjekt
            {
                Filnavn = payloadWrapper.Payload.Filename,
                ReferanseDokumentfil = payloadWrapper.Payload.Filename,
                Format = payloadWrapper.GetFileFormat(),
                Variantformat = payloadWrapper.GetFileVariant(),
            }
        );

        return metadata;
    }

    /// <inheritdoc />
    public Task ValidateConfiguration(
        IReadOnlyList<DataType> configuredDataTypes,
        IReadOnlyList<ProcessTask> configuredProcessTasks
    )
    {
        if (_fiksArkivSettings.Recipient is null)
            throw new FiksArkivConfigurationException(
                $"{nameof(FiksArkivSettings.Recipient)} configuration is required, but missing."
            );
        _fiksArkivSettings.Recipient.Validate(configuredDataTypes, _appModelResolver);

        if (_fiksArkivSettings.Documents is null)
            throw new FiksArkivConfigurationException(
                $"{nameof(FiksArkivSettings.Documents)} configuration is required, but missing."
            );
        _fiksArkivSettings.Documents.Validate(configuredDataTypes);

        _fiksArkivSettings.Metadata?.Validate(configuredDataTypes, _appModelResolver);

        return Task.CompletedTask;
    }
}
