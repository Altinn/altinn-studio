using Altinn.App.Core.Features;
using Altinn.App.Core.Features.Payment.Models;
using Altinn.App.Core.Features.Validation.Default;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Models.Validation;
using Altinn.Platform.Storage.Interface.Models;

namespace Altinn.App.Core.Internal.Process.ProcessTasks;

internal static class PaymentTaskValidation
{
    // The receipt stage cannot wait for payment. Once the workflow claims the instance, Storage refuses
    // the status update that would let that stage finish.
    internal static async Task<ValidationIssue?> ValidateCompletion(
        IProcessReader processReader,
        IInstanceDataAccessor dataAccessor,
        string taskId
    )
    {
        var configuration =
            processReader.GetAltinnTaskExtension(taskId)?.PaymentConfiguration
            ?? throw new ApplicationConfigException(
                "PaymentConfig is missing in the payment process task configuration."
            );
        string paymentDataType = configuration.Validate().PaymentDataType;
        DataElement[] elements = dataAccessor.GetDataElementsForType(paymentDataType).Take(2).ToArray();
        if (elements.Length > 1)
        {
            return BuiltInValidationIssues.TooManyDataElements(1, paymentDataType);
        }

        if (elements.Length == 0)
        {
            return BuiltInValidationIssues.PaymentNotCompleted();
        }

        PaymentInformation payment = await PaymentProcessTask.ReadPaymentInformation(dataAccessor, elements[0]);
        return payment.TaskId == taskId && payment.Status is PaymentStatus.Paid or PaymentStatus.Skipped
            ? null
            : BuiltInValidationIssues.PaymentNotCompleted();
    }
}
