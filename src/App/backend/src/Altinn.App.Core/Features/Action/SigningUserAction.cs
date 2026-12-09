using System.Collections.Immutable;
using System.Globalization;
using Altinn.App.Core.Exceptions;
using Altinn.App.Core.Extensions;
using Altinn.App.Core.Features.Auth;
using Altinn.App.Core.Features.Correspondence.Models;
using Altinn.App.Core.Features.Signing.Exceptions;
using Altinn.App.Core.Features.Signing.Services;
using Altinn.App.Core.Helpers;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Internal.Instances;
using Altinn.App.Core.Internal.Process;
using Altinn.App.Core.Internal.Process.Elements;
using Altinn.App.Core.Internal.Process.Elements.AltinnExtensionProperties;
using Altinn.App.Core.Internal.Sign;
using Altinn.App.Core.Models;
using Altinn.App.Core.Models.Process;
using Altinn.App.Core.Models.Result;
using Altinn.App.Core.Models.UserAction;
using Altinn.Platform.Profile.Models;
using Altinn.Platform.Storage.Interface.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Signee = Altinn.App.Core.Internal.Sign.Signee;

namespace Altinn.App.Core.Features.Action;

/// <summary>
/// Class handling tasks that should happen when action signing is performed.
/// </summary>
internal class SigningUserAction : IUserAction
{
    private readonly IProcessReader _processReader;
    private readonly IAppMetadata _appMetadata;
    private readonly ISigningReceiptService _signingReceiptService;
    private readonly IInstanceClient _instanceClient;
    private readonly ISigningService _signingService;
    private readonly ILogger<SigningUserAction> _logger;
    private readonly ISignClient _signClient;

    /// <summary>
    /// Initializes a new instance of the <see cref="SigningUserAction"/> class
    /// </summary>
    public SigningUserAction(
        IServiceProvider serviceProvider,
        IProcessReader processReader,
        ISignClient signClient,
        IAppMetadata appMetadata,
        ISigningReceiptService signingReceiptService,
        IInstanceClient instanceClient,
        ILogger<SigningUserAction> logger
    )
    {
        _processReader = processReader;
        _signClient = signClient;
        _appMetadata = appMetadata;
        _signingReceiptService = signingReceiptService;
        _instanceClient = instanceClient;
        _signingService = serviceProvider.GetRequiredService<ISigningService>();
        _logger = logger;
    }

    /// <inheritdoc />
    public string Id => "sign";

    /// <inheritdoc />
    /// <exception cref="PlatformHttpException"></exception>
    /// <exception cref="ApplicationConfigException"></exception>
    public async Task<UserActionResult> HandleAction(UserActionContext context)
    {
        var cancellationToken = context.CancellationToken;

        if (context.Authentication is not Authenticated.User and not Authenticated.SystemUser)
        {
            return UserActionResult.FailureResult(
                error: new ActionError { Code = "NoUserId", Message = "User id is missing in token" },
                errorType: ProcessErrorType.Unauthorized
            );
        }

        if (
            _processReader.GetFlowElement(context.Instance.Process.CurrentTask.ElementId) is not ProcessTask currentTask
        )
        {
            return UserActionResult.FailureResult(
                new ActionError() { Code = "NoProcessTask", Message = "Current task is not a process task." }
            );
        }

        _logger.LogInformation(
            "Signing action handler invoked for instance {Id}. In task: {CurrentTaskId}",
            context.Instance.Id,
            currentTask.Id
        );

        ApplicationMetadata appMetadata = _appMetadata.ApplicationMetadata;
        AltinnSignatureConfiguration signatureConfiguration =
            currentTask.ExtensionElements?.TaskExtension?.SignatureConfiguration
            ?? throw new ApplicationConfigException(
                "Missing configuration for signing. Check that the task has a signature configuration and that the data types to sign are defined."
            );
        List<string> dataTypeIds = signatureConfiguration.DataTypesToSign ?? [];
        List<DataType>? dataTypesToSign =
            appMetadata.DataTypes?.Where(d => dataTypeIds.Contains(d.Id, StringComparer.OrdinalIgnoreCase)).ToList()
            ?? throw new ApplicationConfigException(
                "Faulty configuration for signing task. Unable to data types to sign."
            );

        string signatureDataType =
            GetDataTypeForSignature(currentTask, context.Instance.Data, dataTypesToSign)
            ?? throw new ApplicationConfigException(
                "Faulty configuration for signing task. Unable to get data type for signature."
            );

        // A task that signs its own form data has one signer, who signs by submitting: process/next signs the data
        // as the task hands it on, so no signature sits on data that can still change. Only process/next hands the
        // action a SignAndSubmitDeferral.
        bool signsOwnFormData = dataTypesToSign.Exists(dataType => dataType.IsFormDataOfTask(currentTask.Id));
        if (signsOwnFormData && context.SignAndSubmit is null)
        {
            return UserActionResult.FailureResult(
                error: new ActionError()
                {
                    Code = "SignBySubmitting",
                    Message = "This task signs its own form data, so it is signed by submitting it.",
                },
                errorType: ProcessErrorType.Conflict
            );
        }

        if (!string.IsNullOrEmpty(context.OnBehalfOf))
        {
            var canSignOnbehalfOf = await HandleOnBehalfOf(context, signatureConfiguration, cancellationToken);
            if (!canSignOnbehalfOf)
            {
                return UserActionResult.FailureResult(
                    error: new ActionError()
                    {
                        Code = "UnauthorizedOnBehalfOf",
                        Message = "Unauthorized to sign on behalf of.",
                    },
                    errorType: ProcessErrorType.Unauthorized
                );
            }
        }

        List<DataElementSignature> dataElementSignatures = GetDataElementSignatures(
            context.Instance.Data,
            dataTypesToSign
        );
        SignatureContext signatureContext = new(
            new InstanceIdentifier(context.Instance),
            currentTask.Id,
            signatureDataType,
            await GetSignee(context),
            dataElementSignatures
        );

        if (signsOwnFormData && context.SignAndSubmit is { } signAndSubmit)
        {
            signAndSubmit.Defer(
                signatureContext,
                (committedContent, afterSubmitCancellationToken) =>
                    SendSignatureReceipt(
                        context,
                        signatureContext.Signee,
                        dataElementSignatures,
                        signatureConfiguration,
                        committedContent,
                        afterSubmitCancellationToken
                    )
            );
            return UserActionResult.SuccessResult();
        }

        try
        {
            await _signClient.SignDataElements(signatureContext, cancellationToken: cancellationToken);

            // Reloading instance data because we know that storage has added a binary data element to the instance.
            // This is a workaround until we have a better solution for this. Don't take it as inspiration.
            Instance instance = await _instanceClient.GetInstance(
                context.Instance,
                authenticationMethod: null,
                CancellationToken.None
            );
            context.DataMutator.Instance.Data = instance.Data;
        }
        catch (PlatformHttpException)
        {
            return UserActionResult.FailureResult(
                error: new ActionError() { Code = "SignDataElementsFailed", Message = "Failed to sign data elements." },
                errorType: ProcessErrorType.Internal
            );
        }

        await SendSignatureReceipt(
            context,
            signatureContext.Signee,
            dataElementSignatures,
            signatureConfiguration,
            ImmutableDictionary<Guid, ReadOnlyMemory<byte>>.Empty,
            cancellationToken
        );
        return UserActionResult.SuccessResult();
    }

    /// <summary>
    /// Sends the signer a receipt when the task configures correspondence resources, with the signed data as
    /// <paramref name="committedContent"/> holds it, and otherwise from Storage. A failure is logged, not thrown, since
    /// the sign stands.
    /// </summary>
    private async Task SendSignatureReceipt(
        UserActionContext context,
        Signee signee,
        List<DataElementSignature> dataElementSignatures,
        AltinnSignatureConfiguration signatureConfiguration,
        IReadOnlyDictionary<Guid, ReadOnlyMemory<byte>> committedContent,
        CancellationToken cancellationToken
    )
    {
        int correspondenceResourcesCount = signatureConfiguration.CorrespondenceResources?.Count ?? 0;

        if (correspondenceResourcesCount == 0)
        {
            _logger.LogWarning("No correspondence resources found. Skipping sending correspondence.");
            return;
        }

        ServiceResult<SendCorrespondenceResponse?, Exception> res = await CatchError(() =>
            _signingReceiptService.SendSignatureReceipt(
                new InstanceIdentifier(context.Instance),
                signee,
                dataElementSignatures,
                context,
                committedContent,
                signatureConfiguration.CorrespondenceResources,
                cancellationToken
            )
        );

        if (res.Success)
        {
            _logger.LogInformation(
                "Correspondence successfully sent to {Recipients} with id {Id}",
                string.Join(", ", res.Ok.Correspondences.Select(x => x.Recipient)),
                res.Ok.Correspondences[0].CorrespondenceId
            );
        }
        else if (res.Error is ConfigurationException configurationException)
        {
            // TODO: What do we do here? Probably nothing.
            _logger.LogError(
                configurationException,
                "Correspondence send failed: {Exception}",
                configurationException.Message
            );
        }
        else
        {
            // TODO: What do we do here? This failure is pretty silent... but throwing would cause havoc
            _logger.LogWarning("Correspondence configuration error: {Exception}", res.Error.Message);
        }
    }

    internal async Task<bool> HandleOnBehalfOf(
        UserActionContext context,
        AltinnSignatureConfiguration signatureConfiguration,
        CancellationToken cancellationToken
    )
    {
        int? userId = context.Authentication switch
        {
            Authenticated.User user => user.UserId,
            _ => null,
        };

        if (userId is null)
        {
            _logger.LogWarning(
                "Unsupported authentication type for signing on behalf of {OrganizationNumber}",
                context.OnBehalfOf
            );
            return false;
        }

        // Fetch authorized organization signees for the extracted user ID
        var authorizedOrganizations = await _signingService.GetAuthorizedOrganizationSignees(
            context.DataMutator,
            signatureConfiguration,
            userId.Value,
            cancellationToken
        );

        bool isAuthorized = authorizedOrganizations.Any(o => o.OrgNumber == context.OnBehalfOf);

        if (isAuthorized)
        {
            _logger.LogInformation("User is authorized to sign on behalf of {OrganizationNumber}", context.OnBehalfOf);
        }
        else
        {
            _logger.LogWarning("User is not authorized to sign on behalf of {OrganizationNumber}", context.OnBehalfOf);
        }

        return isAuthorized;
    }

    private static string? GetDataTypeForSignature(
        ProcessTask currentTask,
        List<DataElement> dataElements,
        List<DataType>? dataTypesToSign
    )
    {
        var signatureDataType = currentTask.ExtensionElements?.TaskExtension?.SignatureConfiguration?.SignatureDataType;
        if (dataTypesToSign is null or [] || signatureDataType is null)
        {
            return null;
        }

        var dataElementMatchExists = dataElements.Any(de =>
            dataTypesToSign.Any(dt => string.Equals(dt.Id, de.DataType, StringComparison.OrdinalIgnoreCase))
        );
        var allDataTypesAreOptional = dataTypesToSign.All(d => d.MinCount == 0);
        return dataElementMatchExists || allDataTypesAreOptional ? signatureDataType : null;
    }

    private static List<DataElementSignature> GetDataElementSignatures(
        List<DataElement> dataElements,
        List<DataType> dataTypesToSign
    )
    {
        var connectedDataElements = new List<DataElementSignature>();
        if (dataTypesToSign is null or [])
            return connectedDataElements;
        foreach (var dataType in dataTypesToSign)
        {
            connectedDataElements.AddRange(
                dataElements
                    .Where(d => d.DataType.Equals(dataType.Id, StringComparison.OrdinalIgnoreCase))
                    .Select(d => new DataElementSignature(d.Id))
            );
        }

        return connectedDataElements;
    }

    private static async Task<Signee> GetSignee(UserActionContext context)
    {
        switch (context.Authentication)
        {
            case Authenticated.User user:
            {
                UserProfile userProfile = await user.LookupProfile();
                return new Signee
                {
                    UserId = userProfile.UserId.ToString(CultureInfo.InvariantCulture),
                    PersonNumber = userProfile.Party.SSN,
                    OrganizationNumber = context.OnBehalfOf,
                };
            }
            case Authenticated.SystemUser systemUser:
                return new Signee
                {
                    SystemUserId = systemUser.SystemUserId[0],
                    OrganizationNumber = context.OnBehalfOf,
                };
            default:
                throw new SigningException("Could not get signee");
        }
    }

    /// <summary>
    /// Catch exceptions from an async function and return them as a ServiceResult record with the result.
    /// </summary>
    private static async Task<ServiceResult<T, Exception>> CatchError<T>(Func<Task<T>> function)
    {
        try
        {
            var result = await function();
            return result;
        }
        catch (Exception ex)
        {
            return ex;
        }
    }
}
