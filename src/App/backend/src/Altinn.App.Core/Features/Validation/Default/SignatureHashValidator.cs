using System.Diagnostics;
using System.Security.Cryptography;
using Altinn.App.Core.Features.Signing.Models;
using Altinn.App.Core.Features.Signing.Services;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Internal.Process;
using Altinn.App.Core.Internal.Process.Elements.AltinnExtensionProperties;
using Altinn.App.Core.Models;
using Altinn.App.Core.Models.Validation;
using Altinn.Platform.Storage.Interface.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Altinn.App.Core.Features.Validation.Default;

/// <summary>
/// Validates that signature hashes are still valid. It reads the data through the data accessor, which in
/// <c>process/next</c> holds what Storage does not show yet.
/// </summary>
internal sealed class SignatureHashValidator(
    ISigningService signingService,
    IProcessReader processReader,
    IAppMetadata appMetadata,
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

        ApplicationMetadata applicationMetadata = appMetadata.ApplicationMetadata;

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
                    dataAccessor,
                    applicationMetadata
                );

                if (validationIssue != null)
                {
                    return [validationIssue];
                }
            }
        }

        logger.LogInformation("All signature hashes are valid for instance {InstanceId}", instance.Id);

        return [];
    }

    private async Task<ValidationIssue?> ValidateDataElementSignature(
        SignDocument.DataElementSignature dataElementSignature,
        IInstanceDataAccessor dataAccessor,
        ApplicationMetadata applicationMetadata
    )
    {
        Instance instance = dataAccessor.Instance;
        DataType dataType = GetDataType(applicationMetadata, instance, dataElementSignature.DataElementId);
        // The user may not be allowed to read a data type with a read action of its own, so it is read as the service
        // owner, as it always was here.
        if (
            !string.IsNullOrEmpty(dataType.ActionRequiredToRead)
            && !dataAccessor.AuthenticationMethodOverrides.ContainsKey(dataType)
        )
        {
            dataAccessor.OverrideAuthenticationMethod(dataType, StorageAuthenticationMethod.ServiceOwner());
        }

        ReadOnlyMemory<byte> data = await dataAccessor.GetBinaryData(
            new DataElementIdentifier(dataElementSignature.DataElementId)
        );
        string sha256Hash = FormatShaDigest(SHA256.HashData(data.Span));

        if (sha256Hash != dataElementSignature.Sha256Hash)
        {
            logger.LogError(
                "Found an invalid signature for data element {DataElementId} on instance {InstanceId}. Expected hash {ExpectedHash}, calculated hash {CalculatedHash}",
                dataElementSignature.DataElementId,
                instance.Id,
                dataElementSignature.Sha256Hash,
                sha256Hash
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

    private static DataType GetDataType(
        ApplicationMetadata applicationMetadata,
        Instance instance,
        string dataElementId
    )
    {
        DataElement? dataElement = instance.Data.FirstOrDefault(de => de.Id == dataElementId);
        string? dataTypeId = dataElement?.DataType;
        return applicationMetadata.DataTypes.FirstOrDefault(dt => dt.Id == dataTypeId)
            ?? throw new ApplicationConfigException(
                $"Unable to find data type {dataTypeId} for data element {dataElementId} in applicationmetadata.json."
            );
    }

    /// <summary>
    /// Formats a SHA digest with common best practice:<br/>
    /// Lowercase hexadecimal representation without delimiters
    /// </summary>
    /// <param name="digest">The hash code (digest) to format</param>
    /// <returns>String representation of the digest</returns>
    /// <remarks>This mirrors how the altinn-storage formats the Sha digest when creating the signature document, and it must stay in sync.</remarks>
    private static string FormatShaDigest(byte[] digest)
    {
        return Convert.ToHexString(digest).ToLowerInvariant();
    }
}
