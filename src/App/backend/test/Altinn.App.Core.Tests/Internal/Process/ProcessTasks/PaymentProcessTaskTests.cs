using System.Text.Json;
using Altinn.App.Core.Constants;
using Altinn.App.Core.Features;
using Altinn.App.Core.Features.Payment.Exceptions;
using Altinn.App.Core.Features.Payment.Models;
using Altinn.App.Core.Features.Payment.Processors;
using Altinn.App.Core.Features.Process;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Internal.Data;
using Altinn.App.Core.Internal.Pdf;
using Altinn.App.Core.Internal.Process;
using Altinn.App.Core.Internal.Process.Elements.AltinnExtensionProperties;
using Altinn.App.Core.Internal.Process.ProcessTasks;
using Altinn.App.Core.Models;
using Altinn.Platform.Storage.Interface.Enums;
using Altinn.Platform.Storage.Interface.Models;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace Altinn.App.Core.Tests.Internal.Process.ProcessTasks;

public class PaymentProcessTaskTests
{
    [Fact]
    public void ValidateConfiguration_MissingConfiguration_ReturnsError()
    {
        _processReaderMock
            .Setup(r => r.GetAltinnTaskExtension("Task_1"))
            .Returns(new AltinnTaskExtension { PaymentConfiguration = null });

        string finding = Assert.Single(
            _paymentProcessTask.ValidateConfiguration(ValidationContext(HostingEnvironment.Production))
        );

        Assert.Contains("PaymentConfig is missing", finding);
    }

    [Theory]
    [InlineData(null, "receipt", "PaymentDataType")]
    [InlineData(" ", "receipt", "PaymentDataType")]
    [InlineData("payment", null, "PaymentReceiptPdfDataType")]
    public void ValidateConfiguration_RejectsMissingPaymentDataTypes(
        string? paymentType,
        string? receiptType,
        string field
    )
    {
        _processReaderMock
            .Setup(r => r.GetAltinnTaskExtension("Task_1"))
            .Returns(
                new AltinnTaskExtension
                {
                    PaymentConfiguration = new AltinnPaymentConfiguration
                    {
                        PaymentDataType = paymentType,
                        PaymentReceiptPdfDataType = receiptType,
                    },
                }
            );

        string finding = Assert.Single(
            _paymentProcessTask.ValidateConfiguration(ValidationContext(HostingEnvironment.Production))
        );

        Assert.Contains(field, finding);
    }

    [Theory]
    [InlineData(HostingEnvironment.Development, false)]
    [InlineData(HostingEnvironment.Production, true)]
    public void ValidateConfiguration_PaymentDataTypeMustBeAppOwnedDuringDevelopment(
        HostingEnvironment environment,
        bool valid
    )
    {
        _processReaderMock
            .Setup(r => r.GetAltinnTaskExtension("Task_1"))
            .Returns(
                new AltinnTaskExtension
                {
                    PaymentConfiguration = new AltinnPaymentConfiguration
                    {
                        PaymentDataType = "payment",
                        PaymentReceiptPdfDataType = "receipt",
                    },
                }
            );
        ProcessTaskValidationContext context = ValidationContext(environment);
        context.ApplicationMetadata.DataTypes.Add(new DataType { Id = "payment" });

        string[] findings = _paymentProcessTask.ValidateConfiguration(context).ToArray();

        if (valid)
            Assert.Empty(findings);
        else
            Assert.Contains("app:owned", Assert.Single(findings));
    }

    private static ProcessTaskValidationContext ValidationContext(HostingEnvironment environment) =>
        new()
        {
            TaskId = "Task_1",
            Environment = environment,
            ApplicationMetadata = new ApplicationMetadata("ttd/app") { DataTypes = [] },
        };

    private readonly Mock<IPdfService> _pdfServiceMock;
    private readonly Mock<IProcessReader> _processReaderMock;
    private readonly Mock<IPaymentProcessor> _paymentProcessorMock;
    private readonly PaymentProcessTask _paymentProcessTask;
    private readonly AppImplementationFactory _implementations;

    public PaymentProcessTaskTests()
    {
        _pdfServiceMock = new Mock<IPdfService>();
        _processReaderMock = new Mock<IProcessReader>();
        _paymentProcessorMock = new Mock<IPaymentProcessor>();
        _paymentProcessorMock.Setup(x => x.PaymentProcessorId).Returns("paymentProcessorId");

        var services = new ServiceCollection();
        services.AddSingleton(_paymentProcessorMock.Object);
        _implementations = new AppImplementationFactory(services.BuildServiceProvider());

        _paymentProcessTask = new PaymentProcessTask(
            _pdfServiceMock.Object,
            _processReaderMock.Object,
            _implementations
        );
    }

    [Fact]
    public async Task Start_ShouldTerminateProcessorAndRemovePaymentData()
    {
        PaymentInformation paymentInformation = CreatePaymentInformation(PaymentStatus.Created);
        string paymentId = paymentInformation.PaymentDetails!.PaymentId;
        DataElement paymentDataElement = CreatePaymentDataElement();
        Instance instance = CreateInstance(paymentDataElement);
        var dataMutator = CreateDataMutator(instance);
        dataMutator
            .Setup(x => x.GetBinaryData(paymentDataElement))
            .ReturnsAsync(JsonSerializer.SerializeToUtf8Bytes(paymentInformation));

        var altinnTaskExtension = new AltinnTaskExtension { PaymentConfiguration = CreatePaymentConfiguration() };
        _processReaderMock.Setup(x => x.GetAltinnTaskExtension(It.IsAny<string>())).Returns(altinnTaskExtension);
        _paymentProcessorMock
            .Setup(x =>
                x.TerminatePayment(
                    instance,
                    It.Is<PaymentInformation>(payment =>
                        payment.PaymentDetails != null && payment.PaymentDetails.PaymentId == paymentId
                    ),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(true);

        StageResult result = await RunStart(dataMutator.Object);
        Assert.IsType<CompletedStageResult>(result);

        _paymentProcessorMock.Verify(x =>
            x.TerminatePayment(
                instance,
                It.Is<PaymentInformation>(payment =>
                    payment.PaymentDetails != null && payment.PaymentDetails.PaymentId == paymentId
                ),
                It.IsAny<CancellationToken>()
            )
        );
        dataMutator.Verify(x => x.RemoveDataElement(paymentDataElement));
    }

    [Fact]
    public async Task Start_PaidPayment_ShouldLeaveStoredPaymentUntouched()
    {
        PaymentInformation paymentInformation = CreatePaymentInformation(PaymentStatus.Paid);
        DataElement paymentDataElement = CreatePaymentDataElement();
        Instance instance = CreateInstance(paymentDataElement);
        var dataMutator = CreateDataMutator(instance);
        dataMutator
            .Setup(x => x.GetBinaryData(paymentDataElement))
            .ReturnsAsync(JsonSerializer.SerializeToUtf8Bytes(paymentInformation));

        var altinnTaskExtension = new AltinnTaskExtension { PaymentConfiguration = CreatePaymentConfiguration() };
        _processReaderMock.Setup(x => x.GetAltinnTaskExtension(It.IsAny<string>())).Returns(altinnTaskExtension);

        StageResult result = await RunStart(dataMutator.Object);
        Assert.IsType<CompletedStageResult>(result);

        _paymentProcessorMock.Verify(
            x =>
                x.TerminatePayment(It.IsAny<Instance>(), It.IsAny<PaymentInformation>(), It.IsAny<CancellationToken>()),
            Times.Never
        );
        dataMutator.Verify(x => x.RemoveDataElement(It.IsAny<DataElementIdentifier>()), Times.Never);
    }

    [Fact]
    public async Task End_PaymentCompleted_ShouldGeneratePdfReceipt()
    {
        DataElement paymentDataElement = CreatePaymentDataElement();
        Instance instance = CreateInstance(paymentDataElement);
        var dataMutator = CreateDataMutator(instance);
        string taskId = instance.Process.CurrentTask.ElementId;

        var altinnTaskExtension = new AltinnTaskExtension { PaymentConfiguration = CreatePaymentConfiguration() };
        ValidAltinnPaymentConfiguration validPaymentConfiguration = altinnTaskExtension.PaymentConfiguration.Validate();

        _processReaderMock.Setup(x => x.GetAltinnTaskExtension(It.IsAny<string>())).Returns(altinnTaskExtension);
        SetupPaymentInformation(dataMutator, paymentDataElement, PaymentStatus.Paid);
        _pdfServiceMock
            .Setup(x => x.GeneratePdf(instance, taskId, "nb", null, false, null, CancellationToken.None))
            .ReturnsAsync(new byte[] { 1, 2, 3 });

        StageResult result = await RunEnd(dataMutator.Object);
        Assert.IsType<CompletedStageResult>(result);

        _pdfServiceMock.Verify(x => x.GeneratePdf(instance, taskId, "nb", null, false, null, CancellationToken.None));
        dataMutator.Verify(x =>
            x.AddBinaryDataElement(
                validPaymentConfiguration.PaymentReceiptPdfDataType,
                "application/pdf",
                "Betalingskvittering.pdf",
                It.IsAny<ReadOnlyMemory<byte>>(),
                taskId,
                It.IsAny<List<KeyValueEntry>?>()
            )
        );
    }

    [Fact]
    public async Task End_PaymentSkipped_ShouldNotGeneratePdfReceipt()
    {
        DataElement paymentDataElement = CreatePaymentDataElement();
        Instance instance = CreateInstance(paymentDataElement);
        var dataMutator = CreateDataMutator(instance);
        string taskId = instance.Process.CurrentTask.ElementId;

        var altinnTaskExtension = new AltinnTaskExtension { PaymentConfiguration = CreatePaymentConfiguration() };
        ValidAltinnPaymentConfiguration validPaymentConfiguration = altinnTaskExtension.PaymentConfiguration.Validate();

        _processReaderMock.Setup(x => x.GetAltinnTaskExtension(It.IsAny<string>())).Returns(altinnTaskExtension);
        SetupPaymentInformation(dataMutator, paymentDataElement, PaymentStatus.Skipped);

        StageResult result = await RunEnd(dataMutator.Object);
        Assert.IsType<CompletedStageResult>(result);

        _pdfServiceMock.Verify(
            x => x.GeneratePdf(instance, taskId, "nb", null, false, null, CancellationToken.None),
            Times.Never
        );
        dataMutator.Verify(
            x =>
                x.AddBinaryDataElement(
                    validPaymentConfiguration.PaymentReceiptPdfDataType,
                    "application/pdf",
                    "Betalingskvittering.pdf",
                    It.IsAny<ReadOnlyMemory<byte>>(),
                    taskId,
                    It.IsAny<List<KeyValueEntry>?>()
                ),
            Times.Never
        );
    }

    [Fact]
    public async Task End_ReceiptAlreadyStoredByThisTask_KeepsItInsteadOfStoringAnother()
    {
        // The ending step committed the receipt, then ran again: the stage must be idempotent.
        DataElement paymentDataElement = CreatePaymentDataElement();
        DataElement receipt = new()
        {
            Id = Guid.NewGuid().ToString(),
            DataType = "paymentReceiptPdfDataType",
            References =
            [
                new Reference
                {
                    Relation = RelationType.GeneratedFrom,
                    ValueType = ReferenceType.Task,
                    Value = "Task_1",
                },
            ],
        };
        Instance instance = CreateInstance(paymentDataElement, receipt);
        var dataMutator = CreateDataMutator(instance);

        _processReaderMock
            .Setup(x => x.GetAltinnTaskExtension(It.IsAny<string>()))
            .Returns(new AltinnTaskExtension { PaymentConfiguration = CreatePaymentConfiguration() });
        SetupPaymentInformation(dataMutator, paymentDataElement, PaymentStatus.Paid);

        StageResult result = await RunEnd(dataMutator.Object);

        Assert.IsType<CompletedStageResult>(result);
        _pdfServiceMock.VerifyNoOtherCalls();
        dataMutator.Verify(
            x =>
                x.AddBinaryDataElement(
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<string?>(),
                    It.IsAny<ReadOnlyMemory<byte>>(),
                    It.IsAny<string?>(),
                    It.IsAny<List<KeyValueEntry>?>()
                ),
            Times.Never
        );
    }

    [Fact]
    public async Task End_PaymentNotCompleted_FailsRetryably()
    {
        DataElement paymentDataElement = CreatePaymentDataElement();
        Instance instance = CreateInstance(paymentDataElement);
        var dataMutator = CreateDataMutator(instance);
        string taskId = instance.Process.CurrentTask.ElementId;

        var altinnTaskExtension = new AltinnTaskExtension { PaymentConfiguration = CreatePaymentConfiguration() };
        ValidAltinnPaymentConfiguration validPaymentConfiguration = altinnTaskExtension.PaymentConfiguration.Validate();

        _processReaderMock.Setup(x => x.GetAltinnTaskExtension(It.IsAny<string>())).Returns(altinnTaskExtension);
        SetupPaymentInformation(dataMutator, paymentDataElement, PaymentStatus.Created);

        _pdfServiceMock.Verify(
            x => x.GeneratePdf(instance, taskId, "nb", null, false, null, CancellationToken.None),
            Times.Never
        );
        dataMutator.Verify(
            x =>
                x.AddBinaryDataElement(
                    validPaymentConfiguration.PaymentReceiptPdfDataType,
                    "application/pdf",
                    "Betalingskvittering.pdf",
                    It.IsAny<ReadOnlyMemory<byte>>(),
                    taskId,
                    It.IsAny<List<KeyValueEntry>?>()
                ),
            Times.Never
        );

        var failed = Assert.IsType<FailedStageResult>(await RunEnd(dataMutator.Object));
        Assert.Equal(FailureKind.Retryable, failed.Kind);
        Assert.Equal("The payment is not completed.", failed.ErrorMessage);
    }

    [Fact]
    public async Task PrepareAbandon_StoredPaymentIsPaid_RefusesWithoutContactingTheProcessor()
    {
        var (data, _) = StoredPayment(PaymentStatus.Paid);

        var issue = await PaymentProcessTask.PrepareAbandon(
            _processReaderMock.Object,
            _implementations,
            data.Object,
            "Task_1",
            CancellationToken.None
        );

        Assert.Equal("PaymentAlreadyCompleted", issue?.Code);
        _paymentProcessorMock.VerifyNoOtherCalls();
        data.Verify(x => x.RemoveDataElement(It.IsAny<DataElementIdentifier>()), Times.Never);
    }

    [Fact]
    public async Task PrepareAbandon_PaidRecordOfAnotherTask_LetsTheTaskBeLeft()
    {
        var (data, _) = StoredPayment(PaymentStatus.Paid);
        _processReaderMock
            .Setup(r => r.GetAltinnTaskExtension("Task_2"))
            .Returns(new AltinnTaskExtension { PaymentConfiguration = CreatePaymentConfiguration() });

        var issue = await PaymentProcessTask.PrepareAbandon(
            _processReaderMock.Object,
            _implementations,
            data.Object,
            "Task_2",
            CancellationToken.None
        );

        Assert.Null(issue);
        _paymentProcessorMock.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task PrepareAbandon_DuplicateRecords_RefusesBeforeCancellingEither()
    {
        var (data, _) = StoredPayment(PaymentStatus.Created);
        data.Object.Instance.Data.Add(CreatePaymentDataElement());

        var issue = await PaymentProcessTask.PrepareAbandon(
            _processReaderMock.Object,
            _implementations,
            data.Object,
            "Task_1",
            CancellationToken.None
        );

        Assert.Equal("TooManyDataElementsOfType", issue?.Code);
        _paymentProcessorMock.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(true, PaymentStatus.Cancelled, null)]
    [InlineData(false, PaymentStatus.Cancelled, null)]
    [InlineData(false, PaymentStatus.Paid, "PaymentAlreadyCompleted")]
    public async Task PrepareAbandon_StagesTheProcessorOutcomeBeforeLeavingOrRefusing(
        bool terminated,
        PaymentStatus status,
        string? refusal
    )
    {
        var (data, element) = StoredPayment(PaymentStatus.Created);
        var instance = data.Object.Instance;
        _paymentProcessorMock
            .Setup(p => p.TerminatePayment(instance, It.IsAny<PaymentInformation>()))
            .ReturnsAsync(terminated);
        if (!terminated)
        {
            _paymentProcessorMock
                .Setup(p => p.GetPaymentStatus(instance, "payment-123", 125m, null))
                .ReturnsAsync((status, new PaymentDetails { PaymentId = "payment-123", PaymentType = "CARD" }));
        }
        PaymentInformation? staged = null;
        data.Setup(d => d.UpdateBinaryDataElement(element, "application/json", It.IsAny<ReadOnlyMemory<byte>>()))
            .Callback<DataElementIdentifier, string, ReadOnlyMemory<byte>>(
                (_, _, bytes) =>
                    staged = JsonSerializer.Deserialize<PaymentInformation>(bytes.Span, JsonSerializerOptions.Web)
            );

        var issue = await PaymentProcessTask.PrepareAbandon(
            _processReaderMock.Object,
            _implementations,
            data.Object,
            "Task_1",
            CancellationToken.None
        );

        Assert.Equal(refusal, issue?.Code);
        Assert.Equal(status, staged?.Status);
        if (!terminated)
        {
            Assert.Equal("CARD", staged?.PaymentDetails?.PaymentType);
        }
        data.Verify(x => x.RemoveDataElement(It.IsAny<DataElementIdentifier>()), Times.Never);
    }

    [Theory]
    [InlineData(PaymentStatus.Created, PaymentStatus.Created, "payment-123", typeof(PaymentPendingException))]
    [InlineData(PaymentStatus.Failed, PaymentStatus.Cancelled, "different-checkout", typeof(PaymentException))]
    public async Task PrepareAbandon_UnconfirmedCancellation_DoesNotStageAChange(
        PaymentStatus storedStatus,
        PaymentStatus processorStatus,
        string paymentId,
        Type expectedException
    )
    {
        var (data, _) = StoredPayment(storedStatus);
        _paymentProcessorMock
            .Setup(p => p.GetPaymentStatus(data.Object.Instance, "payment-123", 125m, null))
            .ReturnsAsync((processorStatus, new PaymentDetails { PaymentId = paymentId }));

        await Assert.ThrowsAsync(
            expectedException,
            () =>
                PaymentProcessTask.PrepareAbandon(
                    _processReaderMock.Object,
                    _implementations,
                    data.Object,
                    "Task_1",
                    CancellationToken.None
                )
        );

        data.Verify(
            x =>
                x.UpdateBinaryDataElement(
                    It.IsAny<DataElementIdentifier>(),
                    It.IsAny<string>(),
                    It.IsAny<ReadOnlyMemory<byte>>()
                ),
            Times.Never
        );
        data.Verify(x => x.RemoveDataElement(It.IsAny<DataElementIdentifier>()), Times.Never);
    }

    [Theory]
    [InlineData(PaymentStatus.Skipped)]
    [InlineData(PaymentStatus.Cancelled)]
    public async Task Abandon_RemovesClosedPaymentWithoutCallingTheProcessor(PaymentStatus status)
    {
        var (data, element) = StoredPayment(status);

        Assert.Null(
            await PaymentProcessTask.PrepareAbandon(
                _processReaderMock.Object,
                _implementations,
                data.Object,
                "Task_1",
                CancellationToken.None
            )
        );
        Assert.IsType<CompletedStageResult>(await RunAbandon(data.Object));

        _paymentProcessorMock.VerifyNoOtherCalls();
        data.Verify(x => x.RemoveDataElement(element), Times.Once);
    }

    private (Mock<IInstanceDataMutator> Data, DataElement Element) StoredPayment(PaymentStatus status)
    {
        var element = CreatePaymentDataElement();
        var data = CreateDataMutator(CreateInstance(element));
        _processReaderMock
            .Setup(r => r.GetAltinnTaskExtension("Task_1"))
            .Returns(new AltinnTaskExtension { PaymentConfiguration = CreatePaymentConfiguration() });
        SetupPaymentInformation(data, element, status);
        return (data, element);
    }

    [Fact]
    public async Task End_PaymentConfigurationIsNull_ShouldThrowApplicationConfigException()
    {
        _processReaderMock
            .Setup(pr => pr.GetAltinnTaskExtension(It.IsAny<string>()))
            .Returns((AltinnTaskExtension?)null);

        Func<Task> act = () => RunEnd(CreateDataMutator(CreateInstance()).Object);

        await act.Should().ThrowAsync<ApplicationConfigException>().WithMessage("*PaymentConfig is missing*");
    }

    [Fact]
    public async Task End_PaymentDataTypeIsNullOrWhitespace_ShouldThrowApplicationConfigException()
    {
        _processReaderMock
            .Setup(pr => pr.GetAltinnTaskExtension(It.IsAny<string>()))
            .Returns(
                new AltinnTaskExtension
                {
                    PaymentConfiguration = new AltinnPaymentConfiguration { PaymentDataType = "" },
                }
            );

        Func<Task> act = () => RunEnd(CreateDataMutator(CreateInstance()).Object);

        await act.Should().ThrowAsync<ApplicationConfigException>().WithMessage("*PaymentDataType is missing*");
    }

    [Fact]
    public async Task End_ValidConfiguration_ShouldNotThrow()
    {
        DataElement paymentDataElement = CreatePaymentDataElement();
        Instance instance = CreateInstance(paymentDataElement);
        var dataMutator = CreateDataMutator(instance);

        _processReaderMock
            .Setup(pr => pr.GetAltinnTaskExtension(It.IsAny<string>()))
            .Returns(new AltinnTaskExtension { PaymentConfiguration = CreatePaymentConfiguration() });

        SetupPaymentInformation(dataMutator, paymentDataElement, PaymentStatus.Paid);
        _pdfServiceMock
            .Setup(ps =>
                ps.GeneratePdf(
                    It.IsAny<Instance>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    null,
                    false,
                    null,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(new byte[] { 1, 2, 3 });

        Func<Task> act = () => RunEnd(dataMutator.Object);

        await act.Should().NotThrowAsync();
    }

    [Fact]
    public async Task Abandon_PaymentConfigurationIsNull_ShouldThrowApplicationConfigException()
    {
        _processReaderMock
            .Setup(pr => pr.GetAltinnTaskExtension(It.IsAny<string>()))
            .Returns((AltinnTaskExtension?)null);

        Func<Task> act = () => RunAbandon(CreateDataMutator(CreateInstance()).Object);

        await act.Should().ThrowAsync<ApplicationConfigException>().WithMessage("*PaymentConfig is missing*");
    }

    [Fact]
    public async Task Abandon_ValidConfiguration_ShouldNotThrow()
    {
        _processReaderMock
            .Setup(pr => pr.GetAltinnTaskExtension(It.IsAny<string>()))
            .Returns(new AltinnTaskExtension { PaymentConfiguration = CreatePaymentConfiguration() });

        Func<Task> act = () => RunAbandon(CreateDataMutator(CreateInstance()).Object);

        await act.Should().NotThrowAsync();
    }

    private static Mock<IInstanceDataMutator> CreateDataMutator(Instance instance)
    {
        var dataMutator = new Mock<IInstanceDataMutator>();
        dataMutator.Setup(x => x.Instance).Returns(instance);
        return dataMutator;
    }

    private static void SetupPaymentInformation(
        Mock<IInstanceDataMutator> dataMutator,
        DataElement paymentDataElement,
        PaymentStatus status
    )
    {
        dataMutator
            .Setup(x => x.GetBinaryData(paymentDataElement))
            .ReturnsAsync(JsonSerializer.SerializeToUtf8Bytes(CreatePaymentInformation(status)));
    }

    private Task<StageResult> RunStart(IInstanceDataMutator dataMutator) =>
        Run(_paymentProcessTask.ResolvePipeline(LifecyclePhase.Start), dataMutator);

    private Task<StageResult> RunEnd(IInstanceDataMutator dataMutator) =>
        Run(_paymentProcessTask.ResolvePipeline(LifecyclePhase.End), dataMutator);

    private Task<StageResult> RunAbandon(IInstanceDataMutator dataMutator) =>
        Run(_paymentProcessTask.ResolvePipeline(LifecyclePhase.Abandon), dataMutator);

    /// <summary>Runs the stages in order, as the engine would, stopping at the first that does not complete.</summary>
    private static async Task<StageResult> Run(ProcessTaskPipeline pipeline, IInstanceDataMutator dataMutator)
    {
        var context = new StageContext
        {
            InstanceDataMutator = dataMutator,
            WorkflowId = Guid.NewGuid(),
            StepId = Guid.NewGuid(),
        };
        foreach (LifecycleStage stage in pipeline.Stages)
        {
            StageResult result = await stage.Work(context);
            if (result is not CompletedStageResult)
            {
                return result;
            }
        }
        return StageResult.Completed();
    }

    private static Instance CreateInstance(params DataElement[] dataElements)
    {
        return new Instance()
        {
            Id = "1337/fa0678ad-960d-4307-aba2-ba29c9804c9d",
            AppId = "ttd/test",
            Process = new ProcessState
            {
                CurrentTask = new ProcessElementInfo { AltinnTaskType = AltinnTaskTypes.Payment, ElementId = "Task_1" },
            },
            Data = [.. dataElements],
        };
    }

    private static AltinnPaymentConfiguration CreatePaymentConfiguration()
    {
        return new AltinnPaymentConfiguration
        {
            PaymentDataType = "paymentDataType",
            PaymentReceiptPdfDataType = "paymentReceiptPdfDataType",
        };
    }

    private static PaymentInformation CreatePaymentInformation(PaymentStatus status)
    {
        return new PaymentInformation
        {
            TaskId = "Task_1",
            Status = status,
            OrderDetails = new OrderDetails
            {
                PaymentProcessorId = "paymentProcessorId",
                Receiver = new PaymentReceiver { Name = "Receiver" },
                Currency = "NOK",
                OrderLines =
                [
                    new PaymentOrderLine
                    {
                        Id = "line-1",
                        Name = "test",
                        PriceExVat = 100,
                        Quantity = 1,
                        VatPercent = 25,
                    },
                ],
            },
            PaymentDetails = new PaymentDetails { PaymentId = "payment-123" },
        };
    }

    private static DataElement CreatePaymentDataElement()
    {
        return new DataElement
        {
            Id = Guid.NewGuid().ToString(),
            DataType = "paymentDataType",
            ContentType = "application/json",
            Filename = "paymentDataType.json",
        };
    }
}
