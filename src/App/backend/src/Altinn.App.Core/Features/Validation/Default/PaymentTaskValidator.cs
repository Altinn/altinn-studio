using System.Diagnostics;
using System.Net;
using Altinn.App.Core.Constants;
using Altinn.App.Core.Extensions;
using Altinn.App.Core.Features.Payment.Models;
using Altinn.App.Core.Helpers;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Internal.Data;
using Altinn.App.Core.Internal.Process;
using Altinn.App.Core.Internal.Process.ProcessTasks;
using Altinn.App.Core.Models;
using Altinn.App.Core.Models.Validation;
using Altinn.Platform.Storage.Interface.Models;

namespace Altinn.App.Core.Features.Validation.Default;

/// <summary>
/// The receipt stage cannot wait for payment. Once the workflow claims the instance, Storage refuses
/// the status update that would let that stage finish.
/// </summary>
internal sealed class PaymentTaskValidator(IProcessReader processReader, IDataClientWithStorageMetadata dataClient)
    : IValidator
{
    /// <inheritdoc />
    public string TaskId => "*";

    /// <inheritdoc />
    public bool ShouldRunForTask(string taskId)
    {
        try
        {
            return processReader.GetAltinnTaskExtension(taskId)?.TaskType == AltinnTaskTypes.Payment;
        }
        catch (ProcessException)
        {
            // A task without an Altinn extension has no payment configuration.
            return false;
        }
    }

    /// <inheritdoc />
    public bool NoIncrementalValidation => true;

    /// <inheritdoc />
    public Task<bool> HasRelevantChanges(
        IInstanceDataAccessor dataAccessor,
        string taskId,
        DataElementChanges changes
    ) => throw new UnreachableException("Payment validation never runs incrementally.");

    /// <inheritdoc />
    public async Task<List<ValidationIssue>> Validate(
        IInstanceDataAccessor dataAccessor,
        string taskId,
        string? language
    )
    {
        var configuration =
            processReader.GetAltinnTaskExtension(taskId)?.PaymentConfiguration
            ?? throw new ApplicationConfigException(
                "PaymentConfig is missing in the payment process task configuration."
            );
        string paymentDataType = configuration.Validate().PaymentDataType;
        var elements = dataAccessor.GetDataElementsForType(paymentDataType).ToList();
        if (elements.Count > 1)
        {
            // The receipt stage needs exactly one payment even when DefaultTaskValidator allows more.
            DataType dataType = dataAccessor.GetDataType(paymentDataType);
            bool countReported =
                dataType.IsBoundToTask(taskId) && dataType.MaxCount > 0 && elements.Count > dataType.MaxCount;
            return countReported ? [] : [BuiltInValidationIssues.TooManyDataElements(1, paymentDataType)];
        }

        if (elements.Count == 0)
        {
            return [BuiltInValidationIssues.PaymentNotCompleted()];
        }

        PaymentInformation payment = await ReadPayment(dataAccessor.Instance, elements[0]);
        return payment.TaskId == taskId && payment.Status is PaymentStatus.Paid or PaymentStatus.Skipped
            ? []
            : [BuiltInValidationIssues.PaymentNotCompleted()];
    }

    private async Task<PaymentInformation> ReadPayment(Instance instance, DataElement paymentDataElement)
    {
        var instanceId = new InstanceIdentifier(instance);
        Guid dataId = Guid.Parse(paymentDataElement.Id);
        string? expectedBlobVersionId = paymentDataElement.BlobVersionId;
        try
        {
            // The actor may lack read access. Other validators share the accessor and its cache.
            byte[] data = await dataClient.GetDataBytesWithExpectedBlobVersionId(
                instanceId.InstanceOwnerPartyId,
                instanceId.InstanceGuid,
                dataId,
                StorageAuthenticationMethod.ServiceOwner(),
                expectedBlobVersionId
            );
            return PaymentProcessTask.DeserializePaymentInformation(data);
        }
        catch (PlatformHttpException exception)
            when (expectedBlobVersionId is { Length: > 0 }
                && exception.Response.StatusCode == HttpStatusCode.PreconditionFailed
            )
        {
            throw new DataElementContentConflictException(instance.Id, dataId, exception);
        }
    }
}
