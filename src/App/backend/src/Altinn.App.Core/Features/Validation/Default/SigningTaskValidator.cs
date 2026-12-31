using System.Diagnostics;
using Altinn.App.Core.Features.Signing.Models;
using Altinn.App.Core.Features.Signing.Services;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Internal.Process;
using Altinn.App.Core.Internal.Process.Elements.AltinnExtensionProperties;
using Altinn.App.Core.Models;
using Altinn.App.Core.Models.Validation;
using Microsoft.Extensions.Logging;
using Immutable = Altinn.App.Core.Models.Immutable;

namespace Altinn.App.Core.Features.Validation.Default;

/// <summary>
/// Default validator for signing tasks. Validates that all parties have signed the current task.
/// </summary>
internal sealed class SigningTaskValidator : IValidator
{
    private readonly IProcessReader _processReader;
    private readonly ISigningService _signingService;
    private readonly IAppFiles _appFiles;

    /// <summary>
    /// Initializes a new instance of the <see cref="SigningTaskValidator"/> class.
    /// </summary>
    public SigningTaskValidator(
        ILogger<SigningTaskValidator> logger,
        IProcessReader processReader,
        ISigningService signingService,
        IAppFiles appFiles
    )
    {
        _processReader = processReader;
        _signingService = signingService;
        _appFiles = appFiles;
    }

    /// <summary>
    /// We implement <see cref="ShouldRunForTask"/> instead.
    /// </summary>
    public string TaskId => "*";

    /// <summary>
    /// Only runs for tasks that are of type "signing".
    /// </summary>
    public bool ShouldRunForTask(string taskId)
    {
        AltinnTaskExtension? taskConfig;
        try
        {
            taskConfig = _processReader.GetAltinnTaskExtension(taskId);
        }
        catch (Exception)
        {
            return false;
        }

        if (taskConfig is null)
        {
            return false;
        }

        AltinnSignatureConfiguration? signingConfiguration = taskConfig.SignatureConfiguration;

        return signingConfiguration?.RunDefaultValidator is true && taskConfig.TaskType is "signing";
    }

    public bool NoIncrementalValidation => true;

    /// <inheritdoc />
    public Task<bool> HasRelevantChanges(IInstanceDataAccessor dataAccessor, string taskId, DataElementChanges changes)
    {
        throw new UnreachableException(
            "HasRelevantChanges should not be called because NoIncrementalValidation is true."
        );
    }

    /// <inheritdoc />
    /// <remarks>Validates that all required parties have signed the current task.</remarks>
    public async Task<List<ValidationIssue>> Validate(
        IInstanceDataAccessor dataAccessor,
        string taskId,
        string? language
    )
    {
        AltinnSignatureConfiguration signingConfiguration =
            (_processReader.GetAltinnTaskExtension(taskId)?.SignatureConfiguration)
            ?? throw new ApplicationConfigException("Signing configuration not found in AltinnTaskExtension");

        Immutable.ApplicationMetadata appMetadataResult = _appFiles.ApplicationMetadata;

        List<SigneeContext> signeeContextsResult = await _signingService.GetSigneeContexts(
            dataAccessor,
            signingConfiguration,
            CancellationToken.None
        );

        string signatureDataTypeId =
            signingConfiguration.SignatureDataType
            ?? throw new ApplicationConfigException("Didn't find signature data type in app metadata");
        Immutable.DataType signatureDataType =
            appMetadataResult.DataTypes.GetValueOrDefault(signatureDataTypeId)
            ?? throw new ApplicationConfigException("Didn't find signature data type in app metadata");

        int signedCount = signeeContextsResult.Count(signeeContext => signeeContext.SignDocument is not null);
        bool haveMinimumAmountOfSignatures = signedCount >= signatureDataType.MinCount;
        bool allSigneesHaveSigned = signeeContextsResult.All(signeeContext => signeeContext.SignDocument is not null);

        if (haveMinimumAmountOfSignatures && allSigneesHaveSigned)
        {
            return [];
        }

        return
        [
            BuiltInValidationIssues.MissingSignatures(
                signedCount: signedCount,
                signeeCount: signeeContextsResult.Count,
                minCount: signatureDataType.MinCount,
                dataType: signatureDataTypeId
            ),
        ];
    }
}
