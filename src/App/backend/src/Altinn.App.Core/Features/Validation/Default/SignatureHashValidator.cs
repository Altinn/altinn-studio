using System.Diagnostics;
using Altinn.App.Core.Features.Signing.Helpers;
using Altinn.App.Core.Features.Signing.Models;
using Altinn.App.Core.Features.Signing.Services;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Internal.Data;
using Altinn.App.Core.Internal.Process;
using Altinn.App.Core.Internal.Process.Elements.AltinnExtensionProperties;
using Altinn.App.Core.Models;
using Altinn.App.Core.Models.Validation;
using Altinn.Platform.Storage.Interface.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Immutable = Altinn.App.Core.Models.Immutable;

namespace Altinn.App.Core.Features.Validation.Default;

/// <summary>
/// Validates that signature hashes are still valid.
/// </summary>
internal sealed class SignatureHashValidator(
    ISigningService signingService,
    IProcessReader processReader,
    IDataClient dataClient,
    IAppFiles appFiles,
    IHttpContextAccessor httpContextAccessor,
    ILogger<SignatureHashValidator> logger
) : IValidator
{
    private const string SigningTaskType = "signing";

    /// <summary>
    /// We implement <see cref="ShouldRunForTask"/> instead.
    /// </summary>
    public string TaskId => "*";

    /// <summary>
    /// Only runs for tasks that are of type "signing".
    /// </summary>
    public bool ShouldRunForTask(string taskId)
    {
        AltinnTaskExtension? taskConfig = processReader.GetAltinnTaskExtension(taskId);
        return taskConfig?.TaskType is SigningTaskType;
    }

    public bool NoIncrementalValidation => true;

    /// <inheritdoc />
    public Task<bool> HasRelevantChanges(IInstanceDataAccessor dataAccessor, string taskId, DataElementChanges changes)
    {
        throw new UnreachableException(
            "HasRelevantChanges should not be called because NoIncrementalValidation is true."
        );
    }

    public async Task<List<ValidationIssue>> Validate(
        IInstanceDataAccessor dataAccessor,
        string taskId,
        string? language
    )
    {
        CancellationToken cancellationToken = httpContextAccessor.HttpContext?.RequestAborted ?? CancellationToken.None;

        Instance instance = dataAccessor.Instance;

        AltinnSignatureConfiguration signingConfiguration =
            processReader.GetAltinnTaskExtension(taskId)?.SignatureConfiguration
            ?? throw new ApplicationConfigException("Signing configuration not found in AltinnTaskExtension");

        Immutable.ApplicationMetadata applicationMetadata = appFiles.ApplicationMetadata;

        List<SigneeContext> signeeContextsResults = await signingService.GetSigneeContexts(
            dataAccessor,
            signingConfiguration,
            cancellationToken
        );

        foreach (SigneeContext signeeContext in signeeContextsResults)
        {
            List<SignDocument.DataElementSignature> dataElementSignatures =
                signeeContext.SignDocument?.DataElementSignatures ?? [];

            foreach (SignDocument.DataElementSignature dataElementSignature in dataElementSignatures)
            {
                ValidationIssue? validationIssue = await ValidateDataElementSignature(
                    dataElementSignature,
                    instance,
                    applicationMetadata,
                    cancellationToken
                );

                if (validationIssue != null)
                {
                    return [validationIssue];
                }
            }
        }

        var (instanceOwnerPartyId, instanceGuid) = InstanceLogIds.Of(instance);
        logger.LogInformation(
            "All signature hashes are valid for instance {altinn.instance.owner.party.id}/{altinn.instance.guid}",
            instanceOwnerPartyId,
            instanceGuid
        );

        return [];
    }

    private async Task<ValidationIssue?> ValidateDataElementSignature(
        SignDocument.DataElementSignature dataElementSignature,
        Instance instance,
        Immutable.ApplicationMetadata applicationMetadata,
        CancellationToken cancellationToken
    )
    {
        var instanceIdentifier = new InstanceIdentifier(instance);

        await using Stream dataStream = await dataClient.GetBinaryDataStream(
            instanceIdentifier.InstanceOwnerPartyId,
            instanceIdentifier.InstanceGuid,
            Guid.Parse(dataElementSignature.DataElementId),
            HasRestrictedRead(applicationMetadata, instance, dataElementSignature.DataElementId)
                ? StorageAuthenticationMethod.ServiceOwner()
                : null,
            cancellationToken: cancellationToken
        );

        string sha256Hash = await SignatureHashHelper.ComputeHash(dataStream);

        if (sha256Hash != dataElementSignature.Sha256Hash)
        {
            logger.LogWarning(
                "Found an invalid signature for data element {altinn.data.guid} on instance {altinn.instance.owner.party.id}/{altinn.instance.guid}",
                dataElementSignature.DataElementId,
                instanceIdentifier.InstanceOwnerPartyId,
                instanceIdentifier.InstanceGuid
            );

            var dataElement = instance.Data.Find(element => element.Id == dataElementSignature.DataElementId);
            return BuiltInValidationIssues.InvalidSignatureHash(
                dataElementId: dataElementSignature.DataElementId,
                filename: dataElement?.Filename,
                dataType: dataElement?.DataType
            );
        }

        return null;
    }

    private static bool HasRestrictedRead(
        Immutable.ApplicationMetadata applicationMetadata,
        Instance instance,
        string dataElementId
    )
    {
        DataElement? dataElement = instance.Data.FirstOrDefault(de => de.Id == dataElementId);
        string? dataTypeId = dataElement?.DataType;
        Immutable.DataType? dataType = null;
        if (dataTypeId is not null)
        {
            applicationMetadata.DataTypes.TryGetValue(dataTypeId, out dataType);
        }

        if (dataType == null)
        {
            throw new ApplicationConfigException(
                $"Unable to find data type {dataTypeId} for data element {dataElementId} in applicationmetadata.json."
            );
        }

        return !string.IsNullOrEmpty(dataType.ActionRequiredToRead);
    }
}
