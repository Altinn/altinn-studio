using System.Net;
using System.Text.Json;
using Altinn.App.Core.Features;
using Altinn.App.Core.Features.Payment.Models;
using Altinn.App.Core.Features.Validation.Default;
using Altinn.App.Core.Helpers;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Internal.Data;
using Altinn.App.Core.Internal.Process;
using Altinn.App.Core.Internal.Process.Elements.AltinnExtensionProperties;
using Altinn.App.Core.Models;
using Altinn.App.Core.Models.Validation;
using Altinn.Platform.Storage.Interface.Models;
using Moq;

namespace Altinn.App.Core.Tests.Features.Validators.Default;

public sealed class PaymentTaskValidatorTests
{
    private const string TaskId = "Task_Payment";
    private const string PaymentDataType = "paymentInformation";
    private readonly Mock<IProcessReader> _processReader = new();
    private readonly Mock<IInstanceDataAccessor> _accessor = new(MockBehavior.Strict);
    private readonly Mock<IDataClientWithStorageMetadata> _dataClient = new(MockBehavior.Strict);
    private readonly InstanceIdentifier _instanceId = new(1234, Guid.NewGuid());
    private readonly Instance _instance = new() { Data = [] };
    private readonly DataType _dataType = new() { Id = PaymentDataType, ActionRequiredToRead = "pay" };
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
        _instance.Id = _instanceId.GetInstanceId();
        _accessor.SetupGet(a => a.Instance).Returns(_instance);
        _accessor.SetupGet(a => a.DataTypes).Returns([_dataType]);
        _validator = new PaymentTaskValidator(_processReader.Object, _dataClient.Object);
    }

    [Fact]
    public void ShouldRunForTask_OnlyPaymentTasks()
    {
        _processReader
            .Setup(reader => reader.GetAltinnTaskExtension("Task_Data"))
            .Returns(new AltinnTaskExtension { TaskType = "data" });
        _processReader
            .Setup(reader => reader.GetAltinnTaskExtension("Task_WithoutExtension"))
            .Throws(new ProcessException("No AltinnTaskExtension found on task"));

        Assert.True(_validator.ShouldRunForTask(TaskId));
        Assert.False(_validator.ShouldRunForTask("Task_Data"));
        Assert.False(_validator.ShouldRunForTask("Task_WithoutExtension"));
        Assert.False(_validator.ShouldRunForTask("Unknown"));
    }

    [Theory]
    [InlineData(PaymentStatus.Paid)]
    [InlineData(PaymentStatus.Skipped)]
    public async Task Validate_AcceptsCompletedPaymentReadAsServiceOwnerAtTheExpectedVersion(PaymentStatus status)
    {
        StorePayment(TaskId, status);

        Assert.Empty(await _validator.Validate(_accessor.Object, TaskId, null));
    }

    [Theory]
    [InlineData(TaskId, null)]
    [InlineData(TaskId, PaymentStatus.Uninitialized)]
    [InlineData(TaskId, PaymentStatus.Created)]
    [InlineData(TaskId, PaymentStatus.Failed)]
    [InlineData(TaskId, PaymentStatus.Cancelled)]
    [InlineData("Task_Other", PaymentStatus.Paid)]
    [InlineData("Task_Other", PaymentStatus.Skipped)]
    public async Task Validate_RequiresCompletionForThisTaskWithoutDisclosingStatus(
        string paymentTaskId,
        PaymentStatus? status
    )
    {
        if (status.HasValue)
        {
            StorePayment(paymentTaskId, status.Value);
        }

        var issue = Assert.Single(await _validator.Validate(_accessor.Object, TaskId, null));

        Assert.Equal(ValidationIssueSeverity.Error, issue.Severity);
        Assert.Equal("PaymentNotCompleted", issue.Code);
        Assert.Equal("validation_errors.payment_not_completed", issue.CustomTextKey);
        Assert.Null(issue.CustomTextParameters);
        Assert.Null(issue.DataElementId);
    }

    [Theory]
    [InlineData(TaskId, 0)]
    [InlineData(TaskId, 1)]
    [InlineData(TaskId, 2)]
    [InlineData("Task_Other", 1)]
    public async Task Validate_DuplicatePaymentsProduceOneErrorAcrossBothValidators(string boundTask, int maxCount)
    {
        _dataType.TaskIds = [boundTask];
        _dataType.MaxCount = maxCount;
        _instance.Data.Add(NewElement());
        _instance.Data.Add(NewElement());
        var metadata = new Mock<IAppMetadata>();
        metadata
            .SetupGet(m => m.ApplicationMetadata)
            .Returns(new ApplicationMetadata("ttd/app") { DataTypes = [_dataType] });
        var defaultValidator = new DefaultTaskValidator(metadata.Object);

        var issues = await defaultValidator.ValidateTask(_instance, TaskId, null);
        issues.AddRange(await _validator.Validate(_accessor.Object, TaskId, null));

        var issue = Assert.Single(issues);
        Assert.Equal(ValidationIssueSeverity.Error, issue.Severity);
        Assert.Equal(ValidationIssueCodes.InstanceCodes.TooManyDataElementsOfType, issue.Code);
    }

    [Fact]
    public async Task Validate_PaymentVersionMismatchThrowsContentConflict()
    {
        var element = NewElement();
        _instance.Data.Add(element);
        var failure = new PlatformHttpException(HttpStatusCode.PreconditionFailed, "Version mismatch");
        SetupPaymentRead(element, () => throw failure);

        var conflict = await Assert.ThrowsAsync<DataElementContentConflictException>(() =>
            _validator.Validate(_accessor.Object, TaskId, null)
        );

        Assert.Equal(_instance.Id, conflict.InstanceId);
        Assert.Equal(Guid.Parse(element.Id), conflict.DataElementId);
        Assert.Same(failure, conflict.InnerException);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, "version1")]
    [InlineData(HttpStatusCode.PreconditionFailed, null)]
    [InlineData(HttpStatusCode.PreconditionFailed, "")]
    public async Task Validate_StorageErrorsWithoutAVersionMismatchPropagate(HttpStatusCode status, string? version)
    {
        var element = NewElement();
        element.BlobVersionId = version;
        _instance.Data.Add(element);
        var failure = new PlatformHttpException(status, "Storage error");
        SetupPaymentRead(element, () => throw failure);

        var error = await Assert.ThrowsAsync<PlatformHttpException>(() =>
            _validator.Validate(_accessor.Object, TaskId, null)
        );

        Assert.Same(failure, error);
    }

    private static DataElement NewElement() =>
        new()
        {
            Id = Guid.NewGuid().ToString(),
            DataType = PaymentDataType,
            BlobVersionId = "version1",
        };

    private void StorePayment(string taskId, PaymentStatus status)
    {
        var element = NewElement();
        _instance.Data.Add(element);
        var payment = new PaymentInformation
        {
            TaskId = taskId,
            Status = status,
            OrderDetails = new OrderDetails
            {
                PaymentProcessorId = "processor",
                Receiver = new PaymentReceiver(),
                Currency = "NOK",
                OrderLines = [],
            },
        };
        SetupPaymentRead(element, () => JsonSerializer.SerializeToUtf8Bytes(payment, JsonSerializerOptions.Web));
    }

    private void SetupPaymentRead(DataElement element, Func<byte[]> read)
    {
        _dataClient
            .Setup(client =>
                client.GetDataBytesWithExpectedBlobVersionId(
                    _instanceId.InstanceOwnerPartyId,
                    _instanceId.InstanceGuid,
                    Guid.Parse(element.Id),
                    StorageAuthenticationMethod.ServiceOwner(),
                    element.BlobVersionId,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(read);
    }
}
