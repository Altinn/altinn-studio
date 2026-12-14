using System.Text.Json;
using Altinn.App.Core.Constants;
using Altinn.App.Core.Features;
using Altinn.App.Core.Features.Payment;
using Altinn.App.Core.Features.Payment.Models;
using Altinn.App.Core.Features.Process;
using Altinn.App.Core.Features.Validation.Default;
using Altinn.App.Core.Helpers;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Internal.Language;
using Altinn.App.Core.Internal.Pdf;
using Altinn.App.Core.Internal.Process.Elements.AltinnExtensionProperties;
using Altinn.App.Core.Models.Validation;
using Altinn.Platform.Storage.Interface.Enums;
using Altinn.Platform.Storage.Interface.Models;

namespace Altinn.App.Core.Internal.Process.ProcessTasks;

/// <summary>
/// Represents the process task responsible for collecting user payment.
/// </summary>
internal sealed class PaymentProcessTask : IProcessTask, IProcessTaskAbandonPreparer
{
    private static readonly JsonSerializerOptions _jsonSerializerOptions = new(JsonSerializerDefaults.Web);

    private readonly IPdfService _pdfService;
    private readonly IProcessReader _processReader;
    private readonly AppImplementationFactory _appImplementationFactory;

    private const string PdfContentType = "application/pdf";
    private const string ReceiptFileName = "Betalingskvittering.pdf";

    /// <summary>
    /// Initializes a new instance of the <see cref="PaymentProcessTask"/> class.
    /// </summary>
    public PaymentProcessTask(
        IPdfService pdfService,
        IProcessReader processReader,
        AppImplementationFactory appImplementationFactory
    )
    {
        _pdfService = pdfService;
        _processReader = processReader;
        _appImplementationFactory = appImplementationFactory;
    }

    /// <inheritdoc/>
    public string Type => AltinnTaskTypes.Payment;

    /// <inheritdoc/>
    public IEnumerable<string> ValidateConfiguration(ProcessTaskValidationContext context)
    {
        try
        {
            ValidAltinnPaymentConfiguration configuration = GetAltinnPaymentConfiguration(context.TaskId).Validate();
            if (context.Environment == HostingEnvironment.Development)
            {
                AllowedContributorsHelper.EnsureDataTypeIsAppOwned(
                    context.ApplicationMetadata,
                    configuration.PaymentDataType
                );
            }
            return [];
        }
        catch (ApplicationConfigException e)
        {
            return [e.Message];
        }
    }

    /// <inheritdoc/>
    public void DefineStart(PipelineBuilder.Lifecycle pipeline) => pipeline.Stage(CleanupAnyExistingPayment);

    /// <inheritdoc/>
    public void DefineEnd(PipelineBuilder.Lifecycle pipeline) => pipeline.Stage(StoreReceipt);

    /// <inheritdoc/>
    public void DefineAbandon(PipelineBuilder.Lifecycle pipeline) => pipeline.Stage(CleanupAnyExistingPayment);

    /// <inheritdoc/>
    public async Task<ValidationIssue?> PrepareAbandon(
        IInstanceDataMutator dataMutator,
        CancellationToken cancellationToken
    )
    {
        string paymentDataType = GetAltinnPaymentConfiguration(GetTaskId(dataMutator)).Validate().PaymentDataType;
        DataElement[] elements = dataMutator.GetDataElementsForType(paymentDataType).Take(2).ToArray();
        if (elements.Length == 0)
        {
            return null;
        }
        if (elements.Length > 1)
        {
            return BuiltInValidationIssues.TooManyDataElements(1, paymentDataType);
        }

        PaymentInformation payment = await CancelPayment(dataMutator, elements[0], cancellationToken);
        return payment.Status == PaymentStatus.Paid ? BuiltInValidationIssues.PaymentAlreadyCompleted() : null;
    }

    /// <summary>
    /// Stores the receipt of a completed payment. One stage: whether a receipt is due is read from the stored
    /// payment, which costs nothing to repeat, so only generating the receipt is worth retrying. A receipt this
    /// task already stored is kept, so a step run again after it committed does not store a second one.
    /// </summary>
    private async Task<StageResult> StoreReceipt(StageContext context)
    {
        IInstanceDataMutator dataMutator = context.InstanceDataMutator;
        string taskId = GetTaskId(dataMutator);
        ValidAltinnPaymentConfiguration configuration = GetAltinnPaymentConfiguration(taskId).Validate();

        DataElement? paymentDataElement = dataMutator
            .GetDataElementsForType(configuration.PaymentDataType)
            .SingleOrDefault();
        if (paymentDataElement is null)
        {
            return StageResult.FailedRetryable("Payment information not found.");
        }

        PaymentInformation payment = await ReadPaymentInformation(dataMutator, paymentDataElement);
        if (payment.Status == PaymentStatus.Skipped)
        {
            return StageResult.Completed();
        }
        if (payment.Status != PaymentStatus.Paid)
        {
            return StageResult.FailedRetryable("The payment is not completed.");
        }
        if (HasReceiptFrom(dataMutator, configuration.PaymentReceiptPdfDataType, taskId))
        {
            return StageResult.Completed();
        }

        // The actor's language, the one the user chose for the transition, or nb if it has none
        byte[] pdf = await _pdfService.GeneratePdf(
            dataMutator.Instance,
            taskId,
            language: dataMutator.Language ?? LanguageConst.Nb,
            cancellationToken: context.CancellationToken
        );
        dataMutator.AddBinaryDataElement(
            configuration.PaymentReceiptPdfDataType,
            PdfContentType,
            ReceiptFileName,
            pdf,
            generatedFromTask: taskId
        );
        return StageResult.Completed();
    }

    private async Task<StageResult> CleanupAnyExistingPayment(StageContext context)
    {
        IInstanceDataMutator dataMutator = context.InstanceDataMutator;
        string paymentDataType = GetAltinnPaymentConfiguration(GetTaskId(dataMutator)).Validate().PaymentDataType;
        DataElement? element = dataMutator.GetDataElementsForType(paymentDataType).SingleOrDefault();
        if (element is null)
        {
            return StageResult.Completed();
        }

        // A reject already settled the checkout. A workflow enqueued by an older app can still have an open one.
        PaymentInformation payment = await CancelPayment(dataMutator, element, context.CancellationToken);
        if (payment.Status != PaymentStatus.Paid)
        {
            dataMutator.RemoveDataElement(element);
        }
        return StageResult.Completed();
    }

    private async Task<PaymentInformation> CancelPayment(
        IInstanceDataMutator dataMutator,
        DataElement element,
        CancellationToken cancellationToken
    )
    {
        PaymentInformation payment = await ReadPaymentInformation(dataMutator, element);
        PaymentStatus previousStatus = payment.Status;
        await PaymentProcessors.CancelUnlessPaid(
            _appImplementationFactory,
            dataMutator.Instance,
            payment,
            dataMutator.Language,
            cancellationToken
        );
        if (payment.Status != previousStatus)
        {
            StorePaymentInformation(dataMutator, element, payment);
        }

        return payment;
    }

    private static string GetTaskId(IInstanceDataAccessor dataAccessor) =>
        dataAccessor.TaskId
        ?? dataAccessor.Instance.Process?.CurrentTask?.ElementId
        ?? throw new InvalidOperationException("Process task requires a current task id.");

    private static async Task<PaymentInformation> ReadPaymentInformation(
        IInstanceDataAccessor dataAccessor,
        DataElement paymentDataElement
    )
    {
        ReadOnlyMemory<byte> paymentData = await dataAccessor.GetBinaryData(paymentDataElement);
        return DeserializePaymentInformation(paymentData.Span);
    }

    internal static PaymentInformation DeserializePaymentInformation(ReadOnlySpan<byte> paymentData) =>
        JsonSerializer.Deserialize<PaymentInformation>(paymentData, _jsonSerializerOptions)
        ?? throw new InvalidOperationException("Unable to deserialize stored payment information.");

    internal static void StorePaymentInformation(
        IInstanceDataMutator dataMutator,
        DataElement paymentDataElement,
        PaymentInformation payment
    ) =>
        dataMutator.UpdateBinaryDataElement(
            paymentDataElement,
            "application/json",
            JsonSerializer.SerializeToUtf8Bytes(payment, _jsonSerializerOptions)
        );

    /// <summary>
    /// Whether the instance already holds a receipt this task generated. Receipts from earlier visits to the task
    /// are removed when the task starts, so one that is present when the task ends was stored by this transition.
    /// </summary>
    private static bool HasReceiptFrom(IInstanceDataAccessor dataAccessor, string receiptDataType, string taskId) =>
        dataAccessor
            .GetDataElementsForType(receiptDataType)
            .Any(element =>
                element.References?.Exists(reference =>
                    reference.Relation == RelationType.GeneratedFrom
                    && reference.ValueType == ReferenceType.Task
                    && reference.Value == taskId
                )
                    is true
            );

    private AltinnPaymentConfiguration GetAltinnPaymentConfiguration(string taskId)
    {
        AltinnPaymentConfiguration? paymentConfiguration = _processReader
            .GetAltinnTaskExtension(taskId)
            ?.PaymentConfiguration;

        if (paymentConfiguration == null)
        {
            throw new ApplicationConfigException("PaymentConfig is missing in the payment process task configuration.");
        }

        _ = paymentConfiguration.Validate();

        return paymentConfiguration;
    }
}
