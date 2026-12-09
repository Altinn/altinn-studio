#nullable disable

using System.Text.Json;
using Altinn.Platform.Storage.Helpers;
using Altinn.Platform.Storage.Interface.Enums;
using Altinn.Platform.Storage.Interface.Models;
using Altinn.Platform.Storage.Models;
using Altinn.Platform.Storage.Repository;

namespace Altinn.Platform.Storage.Services;

/// <summary>
/// Service class with business logic related to signing
/// </summary>
public class SigningService : ISigningService
{
    private readonly IInstanceRepository _instanceRepository;
    private readonly IApplicationRepository _applicationRepository;
    private readonly IBlobRepository _blobRepository;
    private readonly ILogger<SigningService> _logger;
    private readonly IDataService _dataService;
    private readonly IDataRepository _dataRepository;
    private readonly IApplicationService _applicationService;
    private readonly IInstanceEventService _instanceEventService;
    private readonly IInstanceMutationRepository _instanceMutationRepository;
    private static readonly JsonSerializerOptions _jsonSerializerOptions = new(
        JsonSerializerOptions.Web
    )
    {
        WriteIndented = true,
    };

    /// <summary>
    /// Initializes a new instance of the <see cref="SigningService"/> class.
    /// </summary>
    public SigningService(
        IInstanceRepository instanceRepository,
        IDataService dataService,
        IDataRepository dataRepository,
        IApplicationService applicationService,
        IInstanceEventService instanceEventService,
        IInstanceMutationRepository instanceMutationRepository,
        IApplicationRepository applicationRepository,
        IBlobRepository blobRepository,
        ILogger<SigningService> logger
    )
    {
        _instanceRepository = instanceRepository;
        _dataService = dataService;
        _dataRepository = dataRepository;
        _applicationService = applicationService;
        _instanceEventService = instanceEventService;
        _instanceMutationRepository = instanceMutationRepository;
        _applicationRepository = applicationRepository;
        _blobRepository = blobRepository;
        _logger = logger;
    }

    /// <summary>
    /// Validates a sign request as both the sign endpoint and an aggregate instance mutation's sign take it.
    /// </summary>
    /// <returns>Null when the request is valid, otherwise the error to answer with.</returns>
    public static ServiceError ValidateSignRequest(SignRequest signRequest)
    {
        if (
            string.IsNullOrEmpty(signRequest?.Signee?.UserId)
            && signRequest?.Signee?.SystemUserId is null
        )
        {
            return new ServiceError(
                400,
                "The 'UserId' or 'SystemUserId' parameter must be defined for signee."
            );
        }

        return null;
    }

    /// <inheritdoc/>
    public async Task<SignDocumentCreateResult> CreateSignDocument(
        Guid instanceGuid,
        SignRequest signRequest,
        string performedBy,
        CancellationToken cancellationToken,
        int? expectedInstanceVersion = null,
        int? expectedProcessStateVersion = null
    )
    {
        (Instance instance, long instanceInternalId) = await _instanceRepository.GetOne(
            instanceGuid,
            true,
            cancellationToken
        );

        if (instance == null)
        {
            return new SignDocumentCreateResult(false, new ServiceError(404, "Instance not found"));
        }

        await _instanceRepository.CheckVersions(
            instanceGuid,
            expectedInstanceVersion,
            expectedProcessStateVersion,
            cancellationToken);

        ProcessStatusHelper.EnsureExpectedStatus(instance);

        Application app = await _applicationRepository.FindOne(
            instance.AppId,
            instance.Org,
            cancellationToken
        );

        (bool validDataType, ServiceError serviceError) =
            await _applicationService.ValidateDataTypeForApp(
                instance.Org,
                instance.AppId,
                signRequest.SignatureDocumentDataType,
                instance.Process.CurrentTask?.ElementId
            );
        if (!validDataType)
        {
            return new SignDocumentCreateResult(false, serviceError);
        }

        (SignDocument signDocument, serviceError) = await CreateSignDocument(
            instanceGuid,
            signRequest,
            DateTime.UtcNow,
            dataElementId =>
                _dataService.GenerateSha256Hash(
                    instance.Org,
                    instanceGuid,
                    dataElementId,
                    app.StorageAccountNumber
                )
        );
        if (signDocument is null)
        {
            return new SignDocumentCreateResult(false, serviceError);
        }

        IReadOnlyList<SignDocDownloadResult> existingSignDocuments =
            await FindExistingSignDocumentsForSignee(
                instance,
                app,
                signRequest.SignatureDocumentDataType,
                signDocument.SigneeInfo,
                cancellationToken
            );

        (DataElement stagedDataElement, string stagedBlobVersionId) = await StageSignDocument(
            instance,
            app,
            signRequest,
            signDocument,
            performedBy,
            cancellationToken
        );

        try
        {
            List<InstanceEvent> instanceEvents =
            [
                _instanceEventService.BuildInstanceEvent(InstanceEventType.Signed, instance),
            ];
            foreach (SignDocDownloadResult existingSignDocument in existingSignDocuments)
            {
                instanceEvents.Add(
                    _instanceEventService.BuildInstanceEvent(
                        InstanceEventType.Deleted,
                        instance,
                        existingSignDocument.DataElement
                    )
                );
            }

            InstanceMutationCommit mutation = new(
                [stagedDataElement],
                [],
                [
                    .. existingSignDocuments.Select(
                        existingSignDocument => new InstanceMutationDataElementDelete(
                            existingSignDocument.DataElement,
                            IgnoreLock: true
                        )
                    ),
                ],
                instance,
                [],
                expectedInstanceVersion,
                expectedProcessStateVersion,
                null,
                instanceEvents
            );

            await _instanceMutationRepository.Apply(
                instanceGuid,
                instanceInternalId,
                mutation,
                cancellationToken
            );
        }
        catch
        {
            await DeleteAllocatedBlobVersion(
                instance.Org,
                instanceGuid,
                Guid.Parse(stagedDataElement.Id),
                stagedDataElement.BlobStoragePath,
                stagedBlobVersionId,
                app.StorageAccountNumber
            );
            throw;
        }

        InstanceVersionResult versions = await _instanceRepository.ReadVersions(
            instanceGuid,
            cancellationToken
        );
        (Instance updatedInstance, _) = await _instanceRepository.GetOne(
            instanceGuid,
            true,
            cancellationToken
        );

        foreach (SignDocDownloadResult existingSignDocument in existingSignDocuments)
        {
            await _dataService.CleanupDeletedDataElementBlobs(
                updatedInstance,
                existingSignDocument.DataElement,
                app.StorageAccountNumber,
                CancellationToken.None
            );
        }

        return new SignDocumentCreateResult(
            true,
            null,
            versions.InstanceVersion,
            versions.ProcessStateVersion
        );
    }

    /// <inheritdoc/>
    public async Task<(
        PreparedSignDocument SignDocument,
        ServiceError ServiceError
    )> PrepareSignDocument(
        Guid instanceGuid,
        Instance instance,
        Application application,
        SignRequest signRequest,
        IReadOnlyDictionary<Guid, string> signedBlobStoragePaths,
        DateTime signedTime,
        string createdBy,
        CancellationToken cancellationToken
    )
    {
        (SignDocument signDocument, ServiceError serviceError) = await CreateSignDocument(
            instanceGuid,
            signRequest,
            signedTime,
            dataElementId =>
                _dataService.GenerateBlobSha256Hash(
                    instance.Org,
                    dataElementId,
                    signedBlobStoragePaths[dataElementId],
                    application.StorageAccountNumber
                )
        );
        if (signDocument is null)
        {
            return (null, serviceError);
        }

        IReadOnlyList<SignDocDownloadResult> existingSignDocuments =
            await FindExistingSignDocumentsForSignee(
                instance,
                application,
                signRequest.SignatureDocumentDataType,
                signDocument.SigneeInfo,
                cancellationToken
            );

        // The sign deletes the signee's earlier sign document, so that document cannot be among the signed elements.
        if (
            existingSignDocuments.FirstOrDefault(existingSignDocument =>
                signedBlobStoragePaths.ContainsKey(Guid.Parse(existingSignDocument.DataElement.Id))
            ) is
            { } signedSignDocument
        )
        {
            return (
                null,
                new ServiceError(
                    400,
                    $"Data element {signedSignDocument.DataElement.Id} cannot be signed: the sign replaces it."
                )
            );
        }

        (DataElement stagedDataElement, string stagedBlobVersionId) = await StageSignDocument(
            instance,
            application,
            signRequest,
            signDocument,
            createdBy,
            cancellationToken
        );

        return (
            new PreparedSignDocument(
                stagedDataElement,
                stagedBlobVersionId,
                signDocument,
                [
                    .. existingSignDocuments.Select(existingSignDocument =>
                        existingSignDocument.DataElement
                    ),
                ]
            ),
            null
        );
    }

    private async Task<IReadOnlyList<SignDocDownloadResult>> FindExistingSignDocumentsForSignee(
        Instance instance,
        Application application,
        string signDocDataType,
        Signee signee,
        CancellationToken cancellationToken
    )
    {
        List<DataElement> signingDocDataElements =
            instance.Data?.Where(x => x.DataType == signDocDataType).ToList() ?? [];

        List<Task<SignDocDownloadResult>> downloadAndDeserializeSignDocumentTasks =
            signingDocDataElements
                .Select(async dataElement =>
                {
                    try
                    {
                        await using Stream stream = await _blobRepository.ReadBlob(
                            instance.Org,
                            dataElement.BlobStoragePath,
                            application.StorageAccountNumber,
                            cancellationToken
                        );
                        var signDocument = await JsonSerializer.DeserializeAsync<SignDocument>(
                            stream,
                            cancellationToken: cancellationToken
                        );
                        return new SignDocDownloadResult
                        {
                            DataElement = dataElement,
                            SignDocument = signDocument,
                        };
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(
                            ex,
                            "Error reading or deserializing blob for DataElement {DataElementId} while checking for existing signature.",
                            dataElement.Id
                        );
                        return null;
                    }
                })
                .ToList();

        SignDocDownloadResult[] results = await Task.WhenAll(
            downloadAndDeserializeSignDocumentTasks
        );

        List<SignDocDownloadResult> existingSignDocuments = [];
        foreach (SignDocDownloadResult result in results)
        {
            if (
                result?.SignDocument is null
                || !SigneesAreEqual(result.SignDocument.SigneeInfo, signee)
            )
            {
                continue;
            }

            _logger.LogInformation(
                "Sign document already exists for this signee and will be replaced. Data element id: {DataElementId}",
                result.DataElement.Id
            );

            existingSignDocuments.Add(result);
        }

        return existingSignDocuments;
    }

    private async Task<string> StageSignDocumentDataElementBlob(
        Instance instance,
        Stream stream,
        DataElement dataElement,
        int? storageAccountNumber,
        CancellationToken cancellationToken
    )
    {
        Guid instanceGuid = Guid.Parse(dataElement.InstanceGuid);
        Guid dataElementId = Guid.Parse(dataElement.Id);
        string blobVersionId = await _dataRepository.CreateBlobVersionId(
            instanceGuid,
            dataElementId,
            instance.AppId,
            instance.Org,
            storageAccountNumber,
            cancellationToken
        );
        string blobStoragePath = BlobRepository.GetVersionedBlobPath(
            instance.AppId,
            dataElement.InstanceGuid,
            blobVersionId
        );
        dataElement.BlobStoragePath = blobStoragePath;

        try
        {
            (long length, _) = await _blobRepository.WriteBlob(
                instance.Org,
                stream,
                blobStoragePath,
                storageAccountNumber
            );
            dataElement.Size = length;
        }
        catch
        {
            await DeleteAllocatedBlobVersion(
                instance.Org,
                instanceGuid,
                dataElementId,
                blobStoragePath,
                blobVersionId,
                storageAccountNumber
            );
            throw;
        }

        return blobVersionId;
    }

    private async Task DeleteAllocatedBlobVersion(
        string org,
        Guid instanceGuid,
        Guid dataElementId,
        string blobStoragePath,
        string blobVersionId,
        int? storageAccountNumber
    )
    {
        if (string.IsNullOrEmpty(blobVersionId))
        {
            return;
        }

        if (!string.IsNullOrEmpty(blobStoragePath))
        {
            try
            {
                await _blobRepository.DeleteBlob(org, blobStoragePath, storageAccountNumber);
            }
            catch
            {
                return;
            }
        }

        try
        {
            await _dataRepository.DeleteBlobVersion(
                instanceGuid,
                dataElementId,
                blobVersionId,
                CancellationToken.None
            );
        }
        catch
        {
            // Best-effort compensation must not hide the original signing failure.
        }
    }

    private static async Task<(
        SignDocument SignDocument,
        ServiceError ServiceError
    )> CreateSignDocument(
        Guid instanceGuid,
        SignRequest signRequest,
        DateTime signedTime,
        Func<Guid, Task<(string FileHash, ServiceError ServiceError)>> generateSha256Hash
    )
    {
        var signDocument = new SignDocument
        {
            InstanceGuid = instanceGuid.ToString(),
            SignedTime = signedTime,
            SigneeInfo = new Signee
            {
                UserId = signRequest.Signee.UserId,
                PersonNumber = signRequest.Signee.PersonNumber,
                OrganisationNumber = signRequest.Signee.OrganisationNumber,
                SystemUserId = signRequest.Signee.SystemUserId,
            },
        };

        foreach (
            SignRequest.DataElementSignature dataElementSignature in signRequest.DataElementSignatures
        )
        {
            (string base64Sha256Hash, ServiceError serviceError) = await generateSha256Hash(
                Guid.Parse(dataElementSignature.DataElementId)
            );
            if (string.IsNullOrEmpty(base64Sha256Hash))
            {
                return (null, serviceError);
            }

            signDocument.DataElementSignatures.Add(
                new SignDocument.DataElementSignature
                {
                    DataElementId = dataElementSignature.DataElementId,
                    Sha256Hash = base64Sha256Hash,
                    Signed = dataElementSignature.Signed,
                }
            );
        }

        signDocument.Id = Guid.NewGuid().ToString();
        return (signDocument, null);
    }

    // LocalTest has no StageDataElementBlob: the sign document's data element is made with the sign document's id, as
    // DataElementCreateOptions would make it, and its blob is written to a new blob version.
    private async Task<(DataElement DataElement, string BlobVersionId)> StageSignDocument(
        Instance instance,
        Application application,
        SignRequest signRequest,
        SignDocument signDocument,
        string createdBy,
        CancellationToken cancellationToken
    )
    {
        DataElement dataElement = DataElementHelper.CreateDataElement(
            signRequest.SignatureDocumentDataType,
            null,
            instance,
            signDocument.SignedTime,
            "application/json",
            $"{signRequest.SignatureDocumentDataType}.json",
            0,
            createdBy,
            signRequest.GeneratedFromTask
        );
        dataElement.Id = signDocument.Id;
        dataElement.Locked = true; // Lock the data element to prevent changes after signing

        using var fileStream = new MemoryStream();
        await JsonSerializer.SerializeAsync(
            fileStream,
            signDocument,
            _jsonSerializerOptions,
            cancellationToken
        );

        fileStream.Position = 0;
        string blobVersionId = await StageSignDocumentDataElementBlob(
            instance,
            fileStream,
            dataElement,
            application.StorageAccountNumber,
            cancellationToken
        );

        return (dataElement, blobVersionId);
    }

    private static bool SigneesAreEqual(Signee signee1, Signee signee2) =>
        signee1 is not null
        && signee2 is not null
        && signee1.UserId == signee2.UserId
        && signee1.SystemUserId == signee2.SystemUserId
        && signee1.PersonNumber == signee2.PersonNumber
        && signee1.OrganisationNumber == signee2.OrganisationNumber;
}

#pragma warning disable SA1600 // Elements should be documented
sealed record SignDocDownloadResult
{
    public DataElement DataElement { get; init; }

    public SignDocument SignDocument { get; init; }
}
#pragma warning restore SA1600
