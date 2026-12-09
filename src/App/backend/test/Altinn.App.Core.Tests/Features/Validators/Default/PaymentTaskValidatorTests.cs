using System.Net;
using System.Text.Json;
using Altinn.App.Core.Features;
using Altinn.App.Core.Features.Payment.Models;
using Altinn.App.Core.Features.Validation.Default;
using Altinn.App.Core.Helpers;
using Altinn.App.Core.Internal.Process;
using Altinn.App.Core.Internal.Process.Elements.AltinnExtensionProperties;
using Altinn.App.Core.Models;
using Altinn.App.Core.Models.Validation;
using Altinn.Platform.Storage.Interface.Models;
using Moq;

namespace Altinn.App.Core.Tests.Features.Validators.Default;

public class PaymentTaskValidatorTests
{
    private const string TaskId = "Task_Payment";
    private const string PaymentDataType = "paymentInformation";

    private readonly Mock<IProcessReader> _processReader = new();
    private readonly Mock<IInstanceDataAccessor> _dataAccessor = new();
    private readonly Instance _instance = new() { Data = [] };
    private readonly DataType _paymentDataType = new() { Id = PaymentDataType, ActionRequiredToRead = "pay" };
    private bool _readsAsServiceOwner;
    private readonly PaymentTaskValidator _validator;

    public PaymentTaskValidatorTests()
    {
        _processReader
            .Setup(reader => reader.GetAltinnTaskExtension(TaskId))
            .Returns(
                new AltinnTaskExtension
                {
                    TaskType = "payment",
                    PaymentConfiguration = new AltinnPaymentConfiguration
                    {
                        PaymentDataType = PaymentDataType,
                        PaymentReceiptPdfDataType = "paymentReceipt",
                    },
                }
            );
        _dataAccessor.Setup(accessor => accessor.Instance).Returns(_instance);
        _dataAccessor.Setup(accessor => accessor.DataTypes).Returns([_paymentDataType]);
        _dataAccessor
            .Setup(accessor =>
                accessor.OverrideAuthenticationMethod(
                    _paymentDataType,
                    It.Is<StorageAuthenticationMethod>(method => method.Request is AuthenticationMethod.AltinnToken)
                )
            )
            .Callback(() => _readsAsServiceOwner = true);
        _validator = new PaymentTaskValidator(_processReader.Object);
    }

    [Theory]
    [InlineData(PaymentStatus.Paid)]
    [InlineData(PaymentStatus.Skipped)]
    public async Task Validate_PaidOrSkipped_HasNoIssues(PaymentStatus status)
    {
        StorePayment(status);

        List<ValidationIssue> issues = await _validator.Validate(_dataAccessor.Object, TaskId, language: null);

        Assert.Empty(issues);
    }

    [Theory]
    [InlineData(PaymentStatus.Created)]
    [InlineData(PaymentStatus.Failed)]
    [InlineData(PaymentStatus.Cancelled)]
    public async Task Validate_PaymentNotCompleted_IsAnError(PaymentStatus status)
    {
        StorePayment(status);

        List<ValidationIssue> issues = await _validator.Validate(_dataAccessor.Object, TaskId, language: null);

        ValidationIssue issue = Assert.Single(issues);
        Assert.Equal(ValidationIssueSeverity.Error, issue.Severity);
        Assert.Equal(ValidationIssueCodes.InstanceCodes.PaymentNotCompleted, issue.Code);
        Assert.Equal([status.ToString(), PaymentDataType], issue.CustomTextParameters!.Values);
    }

    [Fact]
    public async Task Validate_NoStoredPayment_IsAnError()
    {
        List<ValidationIssue> issues = await _validator.Validate(_dataAccessor.Object, TaskId, language: null);

        ValidationIssue issue = Assert.Single(issues);
        Assert.Equal(ValidationIssueCodes.InstanceCodes.PaymentNotCompleted, issue.Code);
        Assert.Equal("Uninitialized", issue.CustomTextParameters!["status"]);
    }

    [Fact]
    public async Task Validate_ReadsThePaymentAsTheServiceOwner()
    {
        StorePayment(PaymentStatus.Paid);

        List<ValidationIssue> issues = await _validator.Validate(_dataAccessor.Object, TaskId, language: null);

        Assert.Empty(issues);
        Assert.True(_readsAsServiceOwner);
    }

    [Fact]
    public async Task Validate_SeveralPayments_LeavesTheCountToTheTaskValidator()
    {
        _paymentDataType.TaskIds = [TaskId];
        _paymentDataType.MaxCount = 1;
        StorePayment(PaymentStatus.Skipped);
        StorePayment(PaymentStatus.Skipped);

        List<ValidationIssue> issues = await _validator.Validate(_dataAccessor.Object, TaskId, language: null);

        Assert.Empty(issues);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public async Task Validate_SeveralPaymentsWithinMaxCount_IsAnError(int maxCount)
    {
        _paymentDataType.TaskIds = [TaskId];
        _paymentDataType.MaxCount = maxCount;
        StorePayment(PaymentStatus.Paid);
        StorePayment(PaymentStatus.Paid);

        List<ValidationIssue> issues = await _validator.Validate(_dataAccessor.Object, TaskId, language: null);

        ValidationIssue issue = Assert.Single(issues);
        Assert.Equal(ValidationIssueSeverity.Error, issue.Severity);
        Assert.Equal(ValidationIssueCodes.InstanceCodes.TooManyDataElementsOfType, issue.Code);
    }

    [Fact]
    public void ShouldRunForTask_OnlyPaymentTasks()
    {
        _processReader
            .Setup(reader => reader.GetAltinnTaskExtension("Task_1"))
            .Returns(new AltinnTaskExtension { TaskType = "data" });
        _processReader
            .Setup(reader => reader.GetAltinnTaskExtension("Task_Unknown"))
            .Throws(new InvalidOperationException("No such task"));

        Assert.True(_validator.ShouldRunForTask(TaskId));
        Assert.False(_validator.ShouldRunForTask("Task_1"));
        Assert.False(_validator.ShouldRunForTask("Task_Unknown"));
    }

    [Fact]
    public void RunsOnlyOnSubmit()
    {
        Assert.True(_validator.NoIncrementalValidation);
    }

    private void StorePayment(PaymentStatus status)
    {
        var element = new DataElement { Id = Guid.NewGuid().ToString(), DataType = PaymentDataType };
        _instance.Data.Add(element);
        var payment = new PaymentInformation
        {
            TaskId = TaskId,
            Status = status,
            OrderDetails = new OrderDetails
            {
                PaymentProcessorId = "processor",
                Receiver = new PaymentReceiver(),
                Currency = "NOK",
                OrderLines = [],
            },
        };
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(
            payment,
            new JsonSerializerOptions(JsonSerializerDefaults.Web)
        );
        _dataAccessor
            .Setup(accessor => accessor.GetBinaryData(It.Is<DataElementIdentifier>(id => id.Id == element.Id)))
            .ReturnsAsync(() =>
                _readsAsServiceOwner
                    ? json
                    : throw new PlatformHttpException(HttpStatusCode.Forbidden, "Only the service owner may read it")
            );
    }
}
