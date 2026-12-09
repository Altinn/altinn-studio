using System.Diagnostics;
using Altinn.App.Core.Constants;
using Altinn.App.Core.Extensions;
using Altinn.App.Core.Features.Payment.Models;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Internal.Process;
using Altinn.App.Core.Internal.Process.Elements.AltinnExtensionProperties;
using Altinn.App.Core.Internal.Process.ProcessTasks;
using Altinn.App.Core.Models;
using Altinn.App.Core.Models.Validation;
using Altinn.Platform.Storage.Interface.Models;

namespace Altinn.App.Core.Features.Validation.Default;

/// <summary>
/// Refuses to end a payment task until its stored payment is paid, or skipped because the order costs nothing.
/// </summary>
/// <remarks>
/// The task's end stage stores the receipt only for such a payment, and retries otherwise. Without this check, a
/// submit before the payment completes would hold the instance in processing while the stored status cannot change.
/// It reads the same stored status as the end stage, not the provider's, so the two always agree.
/// </remarks>
internal sealed class PaymentTaskValidator : IValidator
{
    private readonly IProcessReader _processReader;

    public PaymentTaskValidator(IProcessReader processReader)
    {
        _processReader = processReader;
    }

    /// <summary>
    /// The validation source, which process next ignores on a reject the bpmn does not list for the task.
    /// </summary>
    internal static readonly string Source = $"{typeof(PaymentTaskValidator).FullName}-*";

    /// <summary>
    /// We implement <see cref="ShouldRunForTask"/> instead.
    /// </summary>
    public string TaskId => "*";

    public string ValidationSource => Source;

    public bool ShouldRunForTask(string taskId)
    {
        try
        {
            return _processReader.GetAltinnTaskExtension(taskId)?.TaskType == AltinnTaskTypes.Payment;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public bool NoIncrementalValidation => true;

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
        AltinnPaymentConfiguration paymentConfiguration =
            _processReader.GetAltinnTaskExtension(taskId)?.PaymentConfiguration
            ?? throw new ApplicationConfigException(
                "PaymentConfig is missing in the payment process task configuration."
            );
        string paymentDataType = paymentConfiguration.Validate().PaymentDataType;
        DataType dataType = dataAccessor.GetDataType(paymentDataType);

        List<DataElement> paymentDataElements = dataAccessor.GetDataElementsForType(paymentDataType).ToList();
        if (paymentDataElements.Count > 1)
        {
            // The end stage needs exactly one payment. The task validator already reports a count over maxCount.
            bool countReported =
                dataType.IsBoundToTask(taskId)
                && dataType.MaxCount > 0
                && dataType.MaxCount < paymentDataElements.Count;
            return countReported ? [] : [BuiltInValidationIssues.TooManyDataElements(1, paymentDataType)];
        }

        // The end stage reads the payment as the service owner, so the actor who confirms need not be allowed to.
        dataAccessor.OverrideAuthenticationMethod(dataType, StorageAuthenticationMethod.ServiceOwner());
        PaymentStatus status = paymentDataElements is [DataElement paymentDataElement]
            ? (await PaymentProcessTask.ReadPaymentInformation(dataAccessor, paymentDataElement)).Status
            : PaymentStatus.Uninitialized;

        if (status is PaymentStatus.Paid or PaymentStatus.Skipped)
        {
            return [];
        }

        return [BuiltInValidationIssues.PaymentNotCompleted(status.ToString(), paymentDataType)];
    }
}
