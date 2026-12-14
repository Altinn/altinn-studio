using System.Net;
using Altinn.App.Core.Constants;
using Altinn.App.Core.Features;
using Altinn.App.Core.Features.Payment;
using Altinn.App.Core.Features.Payment.Exceptions;
using Altinn.App.Core.Features.Payment.Models;
using Altinn.App.Core.Features.Payment.Processors;
using Altinn.App.Core.Features.Payment.Services;
using Altinn.App.Core.Internal.Data;
using Altinn.App.Core.Internal.Instances;
using Altinn.App.Core.Internal.Language;
using Altinn.App.Core.Internal.Process.Elements.AltinnExtensionProperties;
using Altinn.App.Core.Internal.Storage;
using Altinn.App.Core.Models;
using Altinn.App.Tests.Common.Fixtures;
using Altinn.Platform.Storage.Interface.Models;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Moq;
using Xunit.Abstractions;

namespace Altinn.App.Core.Tests.Features.Payment;

public sealed class PaymentServiceTests
{
    private readonly MockedServiceCollection _fixture = new();

    private const string Language = LanguageConst.Nb;

    private readonly Instance _instance = new Instance()
    {
        Id = "1337/fa0678ad-960d-4307-aba2-ba29c9804c9d",
        Process = new ProcessState
        {
            CurrentTask = new ProcessElementInfo { AltinnTaskType = AltinnTaskTypes.Payment, ElementId = "Task_1" },
        },
        Data = [],
    };

    private const string PaymentDataTypeId = "paymentInformation";

    public PaymentServiceTests(ITestOutputHelper outputHelper)
    {
        _fixture.OutputHelper = outputHelper;
        _fixture.AppMetadata.DataTypes.Add(
            new DataType() { Id = PaymentDataTypeId, AllowedContentTypes = ["application/json"] }
        );
        _fixture.Storage.AddInstance(_instance);
        // Add required services
        _fixture.Services.AddTransient<IPaymentService, PaymentService>();
    }

    private void SetupPaymentProcessor(OrderDetails orderDetails)
    {
        _fixture
            .Mock<IOrderDetailsCalculator>()
            .Setup(p => p.CalculateOrderDetails(_instance, Language, It.IsAny<CancellationToken>()))
            .ReturnsAsync(orderDetails);

        _fixture.Mock<IPaymentProcessor>().Setup(pp => pp.PaymentProcessorId).Returns(orderDetails.PaymentProcessorId);
    }

    [Fact]
    public async Task StartPayment_ReturnsRedirectUrl_WhenPaymentStartedSuccessfully()
    {
        OrderDetails orderDetails = CreateOrderDetails();
        ValidAltinnPaymentConfiguration paymentConfiguration = CreatePaymentConfiguration();
        PaymentInformation paymentInformation = CreatePaymentInformation();
        PaymentDetails paymentDetails =
            paymentInformation.PaymentDetails ?? throw new NullReferenceException("PaymentDetails should not be null");

        SetupPaymentProcessor(orderDetails);
        _fixture
            .Mock<IPaymentProcessor>()
            .Setup(p => p.StartPayment(_instance, orderDetails, Language))
            .ReturnsAsync(paymentDetails)
            .Verifiable(Times.Once);

        // Act
        await using var sp = _fixture.BuildServiceProvider();
        var paymentService = sp.GetRequiredService<IPaymentService>();
        var data = await PaymentData(sp);
        (PaymentInformation paymentInformationResult, bool alreadyPaid) = await paymentService.StartPayment(
            data,
            paymentConfiguration,
            Language
        );

        // Assert
        paymentInformationResult.PaymentDetails.Should().NotBeNull();
        paymentInformationResult
            .PaymentDetails!.RedirectUrl.Should()
            .Be(paymentInformation.PaymentDetails!.RedirectUrl);
        paymentInformationResult.OrderDetails.Should().BeEquivalentTo(orderDetails);
        paymentInformationResult
            .OrderDetails.PaymentProcessorId.Should()
            .Be(paymentInformation.OrderDetails.PaymentProcessorId);
        alreadyPaid.Should().BeFalse();

        _fixture.VerifyMocks();
    }

    [Fact]
    public async Task StartPayment_ReturnsAlreadyPaidTrue_WhenPaymentIsAlreadyPaid()
    {
        OrderDetails orderDetails = CreateOrderDetails();
        ValidAltinnPaymentConfiguration paymentConfiguration = CreatePaymentConfiguration();

        // Add OrderDetailsCalculator mock with no setup (it is never used, but required for the service to initialize)
        _fixture.Mock<IOrderDetailsCalculator>();

        // Act
        await using var sp = _fixture.BuildServiceProvider();
        var paymentService = sp.GetRequiredService<IPaymentService>();
        var dataService = sp.GetRequiredService<IDataService>();
        // setup dat
        await dataService.InsertJsonObject(
            new InstanceIdentifier(_instance),
            PaymentDataTypeId,
            new PaymentInformation
            {
                TaskId = "Task_1",
                Status = PaymentStatus.Paid,
                OrderDetails = orderDetails,
                PaymentDetails = new PaymentDetails { PaymentId = "id", RedirectUrl = "url" },
            }
        );
        var data = await PaymentData(sp);
        (PaymentInformation paymentInformationResult, bool alreadyPaid) = await paymentService.StartPayment(
            data,
            paymentConfiguration,
            Language
        );

        // Assert
        paymentInformationResult.PaymentDetails.Should().NotBeNull();
        alreadyPaid.Should().BeTrue();
        _fixture.VerifyMocks();
    }

    [Fact]
    public async Task StartPayment_ThrowsException_WhenOrderDetailsCannotBeRetrieved()
    {
        ValidAltinnPaymentConfiguration paymentConfiguration = CreatePaymentConfiguration();

        _fixture
            .Mock<IOrderDetailsCalculator>()
            .Setup(odc => odc.CalculateOrderDetails(_instance, Language, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new Exception("Could not calculate order details"));

        _fixture.Mock<IPaymentProcessor>().Setup(x => x.PaymentProcessorId).Returns("paymentProcessorId");

        // Act & Assert
        await using var sp = _fixture.BuildServiceProvider();
        var paymentService = sp.GetRequiredService<IPaymentService>();
        var data = await PaymentData(sp);
        var exception = await Assert.ThrowsAsync<Exception>(() =>
            paymentService.StartPayment(data, paymentConfiguration, Language)
        );
        Assert.Equal("Could not calculate order details", exception.Message);
        _fixture.VerifyMocks();
    }

    [Fact]
    public async Task StartPayment_ThrowsException_WhenPaymentCannotBeStarted()
    {
        OrderDetails orderDetails = CreateOrderDetails();
        ValidAltinnPaymentConfiguration paymentConfiguration = CreatePaymentConfiguration();

        _fixture
            .Mock<IOrderDetailsCalculator>()
            .Setup(pp => pp.CalculateOrderDetails(_instance, Language, It.IsAny<CancellationToken>()))
            .ReturnsAsync(orderDetails)
            .Verifiable(Times.Once);

        _fixture
            .Mock<IPaymentProcessor>()
            .Setup(x => x.PaymentProcessorId)
            .Returns(orderDetails.PaymentProcessorId)
            .Verifiable(Times.AtLeastOnce);
        _fixture
            .Mock<IPaymentProcessor>()
            .Setup(pp => pp.StartPayment(_instance, orderDetails, Language, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new Exception("ddasdfg"))
            .Verifiable(Times.Once);

        // Act & Assert
        await using var sp = _fixture.BuildServiceProvider();
        var paymentService = sp.GetRequiredService<IPaymentService>();
        var data = await PaymentData(sp);
        var exception = await Assert.ThrowsAsync<Exception>(() =>
            paymentService.StartPayment(data, paymentConfiguration, Language)
        );
        Assert.Equal("ddasdfg", exception.Message);
        _fixture.VerifyMocks();
    }

    [Fact]
    public async Task CheckAndStorePaymentInformation_PreviewsOrder_WhenNoPaymentInformationFound()
    {
        OrderDetails orderDetails = CreateOrderDetails();
        ValidAltinnPaymentConfiguration paymentConfiguration = CreatePaymentConfiguration();

        SetupPaymentProcessor(orderDetails);

        // Act
        await using var sp = _fixture.BuildServiceProvider();
        var paymentService = sp.GetRequiredService<IPaymentService>();
        PaymentInformation? result = await paymentService.CheckAndStorePaymentStatus(
            new InstanceWithStorageMetadata(_instance, StorageVersionMetadata.Empty),
            paymentConfiguration,
            Language
        );

        // Assert
        result.Should().NotBeNull();
        _instance.Process.CurrentTask.ElementId.Should().Be(result!.TaskId);
        orderDetails.Should().BeEquivalentTo(result.OrderDetails);
        result.PaymentDetails.Should().BeNull();
        result.Status.Should().Be(PaymentStatus.Uninitialized);
        _fixture.VerifyMocks();
    }

    [Fact]
    public async Task CheckAndStorePaymentInformation_ThrowsException_WhenUnableToCheckPaymentStatus()
    {
        OrderDetails orderDetails = CreateOrderDetails();
        ValidAltinnPaymentConfiguration paymentConfiguration = CreatePaymentConfiguration();
        PaymentInformation paymentInformation = CreatePaymentInformation();
        paymentInformation.TaskId = "Task_1";

        SetupPaymentProcessor(orderDetails);

        _fixture
            .Mock<IPaymentProcessor>()
            .Setup(x =>
                x.GetPaymentStatus(
                    It.IsAny<Instance>(),
                    It.IsAny<string>(),
                    It.IsAny<decimal>(),
                    Language,
                    It.IsAny<CancellationToken>()
                )
            )
            .ThrowsAsync(new PaymentException("Some exception"));

        // Act & Assert
        await using var sp = _fixture.BuildServiceProvider();
        var dataService = sp.GetRequiredService<IDataService>();
        await dataService.InsertJsonObject(new InstanceIdentifier(_instance), PaymentDataTypeId, paymentInformation);
        var paymentService = sp.GetRequiredService<IPaymentService>();
        var fetched = await ReadInstance(sp);
        var exception = await Assert.ThrowsAsync<PaymentException>(() =>
            paymentService.CheckAndStorePaymentStatus(fetched, paymentConfiguration, Language)
        );
        Assert.Equal("Some exception", exception.Message);
        _fixture.VerifyMocks();
    }

    [Fact]
    public async Task CheckAndStorePaymentInformation_ReturnsPaymentInformation_WhenPaymentStatusCheckedSuccessfully()
    {
        OrderDetails orderDetails = CreateOrderDetails();
        ValidAltinnPaymentConfiguration paymentConfiguration = CreatePaymentConfiguration();
        PaymentInformation paymentInformation = CreatePaymentInformation();
        paymentInformation.TaskId = "Task_1";

        SetupPaymentProcessor(orderDetails);

        _fixture
            .Mock<IPaymentProcessor>()
            .Setup(pp =>
                pp.GetPaymentStatus(
                    It.IsAny<Instance>(),
                    It.IsAny<string>(),
                    It.IsAny<decimal>(),
                    Language,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(
                (PaymentStatus.Paid, new PaymentDetails { PaymentId = "paymentId", RedirectUrl = "redirect url" })
            );

        // Act
        await using var sp = _fixture.BuildServiceProvider();

        var dataService = sp.GetRequiredService<IDataService>();
        await dataService.InsertJsonObject(new InstanceIdentifier(_instance), PaymentDataTypeId, paymentInformation);

        var paymentService = sp.GetRequiredService<IPaymentService>();
        PaymentInformation? result = await paymentService.CheckAndStorePaymentStatus(
            await ReadInstance(sp),
            paymentConfiguration,
            Language
        );

        // Assert
        result.Should().NotBeNull();
        result!.PaymentDetails.Should().NotBeNull();
        result.Status.Should().Be(PaymentStatus.Paid);
        _fixture.VerifyMocks();
    }

    [Theory]
    [InlineData(PaymentStatus.Cancelled)]
    [InlineData(PaymentStatus.Failed)]
    [InlineData(PaymentStatus.Skipped)]
    public async Task StartPayment_ReplacesClosedPaymentWithoutTerminatingItAgain(PaymentStatus status)
    {
        OrderDetails order = CreateOrderDetails();
        SetupPaymentProcessor(order);
        var existing = CreatePaymentInformation();
        existing.Status = status;
        if (status is PaymentStatus.Skipped or PaymentStatus.Failed)
        {
            existing.PaymentDetails = null;
        }
        _fixture
            .Mock<IPaymentProcessor>()
            .Setup(p => p.StartPayment(_instance, order, Language))
            .ReturnsAsync(new PaymentDetails { PaymentId = "new" });

        await using var sp = _fixture.BuildServiceProvider();
        var dataService = sp.GetRequiredService<IDataService>();
        await dataService.InsertJsonObject(new InstanceIdentifier(_instance), PaymentDataTypeId, existing);

        var service = sp.GetRequiredService<IPaymentService>();
        var data = await PaymentData(sp);
        await service.StartPayment(data, CreatePaymentConfiguration(), Language);
        await data.SaveChanges(data.GetDataElementChanges(false), requireInstanceVersion: true);

        var (_, stored) = await dataService.GetByType<PaymentInformation>(_instance, PaymentDataTypeId);
        Assert.Equal("new", stored?.PaymentDetails?.PaymentId);
    }

    [Fact]
    public async Task StartPayment_WhenTheCheckoutWasPaidBeforeCancellation_KeepsIt()
    {
        var existing = CreatePaymentInformation();
        var details = CreatePaymentDetails();
        _fixture.Mock<IOrderDetailsCalculator>();
        var processor = _fixture.Mock<IPaymentProcessor>();
        processor.Setup(p => p.PaymentProcessorId).Returns(existing.OrderDetails.PaymentProcessorId);
        processor.Setup(p => p.TerminatePayment(_instance, It.IsAny<PaymentInformation>())).ReturnsAsync(false);
        processor
            .Setup(p => p.GetPaymentStatus(_instance, details.PaymentId, 0m, Language))
            .ReturnsAsync((PaymentStatus.Paid, details));

        await using var sp = _fixture.BuildServiceProvider();
        var dataService = sp.GetRequiredService<IDataService>();
        DataElement original = await dataService.InsertJsonObject(
            new InstanceIdentifier(_instance),
            PaymentDataTypeId,
            existing
        );

        var service = sp.GetRequiredService<IPaymentService>();
        var data = await PaymentData(sp);
        var (payment, alreadyPaid) = await service.StartPayment(data, CreatePaymentConfiguration(), Language);

        Assert.True(alreadyPaid);
        Assert.Equal(PaymentStatus.Paid, payment.Status);
        Assert.Equal(original.Id, Assert.Single(_instance.Data).Id);
    }

    [Fact]
    public async Task StartPayment_UnconfirmedCancellationLeavesTheStoredPaymentIntact()
    {
        var payment = CreatePaymentInformation();
        var details = CreatePaymentDetails();
        SetupPaymentProcessor(payment.OrderDetails);
        var processor = _fixture.Mock<IPaymentProcessor>();
        processor.Setup(p => p.TerminatePayment(_instance, It.IsAny<PaymentInformation>())).ReturnsAsync(false);
        processor
            .Setup(p => p.GetPaymentStatus(_instance, details.PaymentId, 0m, Language))
            .ReturnsAsync((PaymentStatus.Created, details));
        await using var sp = _fixture.BuildServiceProvider();
        var dataService = sp.GetRequiredService<IDataService>();
        var original = await dataService.InsertJsonObject(
            new InstanceIdentifier(_instance),
            PaymentDataTypeId,
            payment
        );
        var data = await PaymentData(sp);
        await Assert.ThrowsAsync<PaymentPendingException>(() =>
            sp.GetRequiredService<IPaymentService>().StartPayment(data, CreatePaymentConfiguration(), Language)
        );
        Assert.Empty(data.GetDataElementChanges(false).AllChanges);
        Assert.Equal(original.Id, Assert.Single(_instance.Data).Id);
    }

    [Fact]
    public async Task StartPayment_ShouldThrowPaymentException_WhenOrderDetailsCalculatorIsNull()
    {
        // Arrange
        ValidAltinnPaymentConfiguration paymentConfiguration = new() { PaymentDataType = "paymentDataType" };

        // Act & Assert
        await using var sp = _fixture.BuildServiceProvider();
        var paymentService = sp.GetRequiredService<IPaymentService>();
        var data = await PaymentData(sp);
        var exception = await Assert.ThrowsAsync<PaymentException>(async () =>
            await paymentService.StartPayment(data, paymentConfiguration, Language)
        );

        Assert.Equal(
            "You must add an implementation of the IOrderDetailsCalculator interface to the DI container. See payment related documentation.",
            exception.Message
        );
    }

    [Fact]
    public async Task CheckPaymentStatus_DoesNotPersistUpdatedStatus()
    {
        OrderDetails orderDetails = CreateOrderDetails();
        ValidAltinnPaymentConfiguration paymentConfiguration = CreatePaymentConfiguration();
        PaymentInformation paymentInformation = CreatePaymentInformation();
        paymentInformation.TaskId = "Task_other";

        SetupPaymentProcessor(orderDetails);

        _fixture
            .Mock<IPaymentProcessor>()
            .Setup(pp =>
                pp.GetPaymentStatus(
                    It.IsAny<Instance>(),
                    It.IsAny<string>(),
                    It.IsAny<decimal>(),
                    Language,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(
                (PaymentStatus.Paid, new PaymentDetails { PaymentId = "paymentId", RedirectUrl = "redirect url" })
            );

        await using var sp = _fixture.BuildServiceProvider();

        var dataService = sp.GetRequiredService<IDataService>();
        await dataService.InsertJsonObject(new InstanceIdentifier(_instance), PaymentDataTypeId, paymentInformation);

        var paymentService = sp.GetRequiredService<IPaymentService>();
        PaymentInformation? result = await paymentService.CheckPaymentStatus(
            _instance,
            paymentConfiguration,
            taskId: "Task_other",
            Language
        );

        result.Should().NotBeNull();
        result!.Status.Should().Be(PaymentStatus.Paid);

        // Status on disk should be unchanged.
        (_, PaymentInformation? stored) = await dataService.GetByType<PaymentInformation>(_instance, PaymentDataTypeId);
        stored.Should().NotBeNull();
        stored!.Status.Should().NotBe(PaymentStatus.Paid);

        _fixture.VerifyMocks();
    }

    [Fact]
    public async Task CheckAndStorePaymentStatus_ShouldThrowPaymentException_WhenOrderDetailsCalculatorIsNull()
    {
        var paymentConfiguration = new AltinnPaymentConfiguration
        {
            PaymentDataType = "paymentDataType",
            PaymentReceiptPdfDataType = "paymentReceiptPdfDataType",
        };

        // Act
        await using var sp = _fixture.BuildServiceProvider();
        var paymentService = sp.GetRequiredService<IPaymentService>();
        var exception = await Assert.ThrowsAsync<PaymentException>(async () =>
            await paymentService.CheckAndStorePaymentStatus(
                new InstanceWithStorageMetadata(_instance, StorageVersionMetadata.Empty),
                paymentConfiguration.Validate(),
                LanguageConst.En
            )
        );

        // Assert
        Assert.Equal(
            "You must add an implementation of the IOrderDetailsCalculator interface to the DI container. See payment related documentation.",
            exception.Message
        );
        _fixture.VerifyMocks();
    }

    [Fact]
    public async Task IsPaymentCompleted_ShouldThrowPaymentException_WhenPaymentInformationNotFound()
    {
        // Arrange
        ValidAltinnPaymentConfiguration paymentConfiguration = CreatePaymentConfiguration();

        // Act & Assert
        await using var sp = _fixture.BuildServiceProvider();
        var paymentService = sp.GetRequiredService<IPaymentService>();
        var exception = await Assert.ThrowsAsync<PaymentException>(async () =>
            await paymentService.GetPaymentStatus(_instance, paymentConfiguration)
        );
        Assert.Equal("Payment information not found.", exception.Message);
        _fixture.VerifyMocks();
    }

    [Fact]
    public async Task GetPaymentStatus_ShouldReturn_CorrectStatus()
    {
        // Arrange
        ValidAltinnPaymentConfiguration paymentConfiguration = CreatePaymentConfiguration();
        PaymentInformation paymentInformation = CreatePaymentInformation();
        paymentInformation.Status = PaymentStatus.Paid;

        _fixture
            .Mock<IDataService>()
            .Setup(ds =>
                ds.GetByType<PaymentInformation>(
                    _instance,
                    PaymentDataTypeId,
                    It.IsAny<StorageAuthenticationMethod?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync((Guid.NewGuid(), paymentInformation));

        // Act
        await using var sp = _fixture.BuildServiceProvider();
        var paymentService = sp.GetRequiredService<IPaymentService>();
        PaymentStatus result = await paymentService.GetPaymentStatus(_instance, paymentConfiguration);

        // Assert
        result.Should().Be(PaymentStatus.Paid);
        _fixture.VerifyMocks();
    }

    private Task<InstanceWithStorageMetadata> ReadInstance(WrappedServiceProvider sp) =>
        sp.GetRequiredService<IInstanceClientWithStorageMetadata>().GetInstanceWithStorageMetadata(_instance);

    [Theory]
    [InlineData(PaymentStatus.Created)]
    [InlineData(PaymentStatus.Paid)]
    public async Task Webhook_ConfirmsTheVersionThatContainsThePaidPayment(PaymentStatus storedStatus)
    {
        var payment = CreatePaymentInformation();
        payment.TaskId = "Task_1";
        payment.Status = storedStatus;
        payment.OrderDetails = CreateOrderDetails();
        if (storedStatus == PaymentStatus.Created)
        {
            SetupPaymentProcessor(payment.OrderDetails);
            _fixture
                .Mock<IPaymentProcessor>()
                .Setup(p =>
                    p.GetPaymentStatus(
                        It.IsAny<Instance>(),
                        payment.PaymentDetails!.PaymentId,
                        payment.OrderDetails.TotalPriceIncVat,
                        null
                    )
                )
                .ReturnsAsync((PaymentStatus.Paid, payment.PaymentDetails!))
                .Verifiable(Times.Once());
        }

        _fixture.FakeHttpMessageHandler.RegisterJsonEndpoint(
            HttpMethod.Put,
            $"/{_instance.AppId}/instances/{_instance.Id}/process/next",
            new { }
        );
        await using var sp = _fixture.BuildServiceProvider();
        var dataService = sp.GetRequiredService<IDataService>();
        await dataService.InsertJsonObject(new InstanceIdentifier(_instance), PaymentDataTypeId, payment);
        var service = sp.GetRequiredService<IPaymentService>();
        var before = await ReadInstance(sp);
        await service.HandlePaymentCompletedWebhook(
            before,
            CreatePaymentConfiguration(),
            payment.PaymentDetails!.PaymentId
        );

        var after = await ReadInstance(sp);
        var (_, stored) = await dataService.GetByType<PaymentInformation>(after.Instance, PaymentDataTypeId);
        Assert.Equal(PaymentStatus.Paid, stored?.Status);
        var confirmation = Assert.Single(_fixture.FakeHttpMessageHandler.RequestResponses);
        Assert.Equal(
            after.Metadata.InstanceVersion.ToString(),
            Assert.Single(
                confirmation.RequestHeaders.GetValues(StoragePreconditionHeaders.IfInstanceVersionMatchHeaderName)
            )
        );
        if (storedStatus == PaymentStatus.Paid)
        {
            Assert.Equal(before.Metadata, after.Metadata);
        }
        _fixture.VerifyMocks();
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, false)]
    [InlineData(HttpStatusCode.ServiceUnavailable, true)]
    [InlineData(HttpStatusCode.Conflict, true)]
    public async Task Webhook_RetriesFailedConfirmationUnlessForbidden(HttpStatusCode status, bool retry)
    {
        if (retry)
        {
            await Assert.ThrowsAsync<PaymentException>(() => NotifyPaidPayment(status, "Unavailable"));
        }
        else
        {
            await NotifyPaidPayment(status, "{}");
        }
        Assert.Single(_fixture.FakeHttpMessageHandler.RequestResponses);
    }

    [Fact]
    public async Task Webhook_LogsTheConfirmationConflictWithoutLoggingValidationData()
    {
        var logger = new FakeLogger<PaymentService>();
        _fixture.Services.AddSingleton<ILogger<PaymentService>>(logger);
        const string problem =
            """{"title":"Validation failed","detail":"One error","validationIssues":[{"description":"Private value"}]}""";

        await Assert.ThrowsAsync<PaymentException>(() => NotifyPaidPayment(HttpStatusCode.Conflict, problem));

        var warning = Assert.Single(logger.Collector.GetSnapshot(), entry => entry.Level == LogLevel.Warning);
        Assert.Contains("Validation failed", warning.Message);
        Assert.Contains("One error", warning.Message);
        Assert.DoesNotContain("Private value", warning.Message);
    }

    private async Task NotifyPaidPayment(HttpStatusCode status, string responseBody)
    {
        var payment = CreatePaymentInformation();
        payment.TaskId = "Task_1";
        payment.Status = PaymentStatus.Paid;
        _fixture.FakeHttpMessageHandler.RegisterEndpoint(
            HttpMethod.Put,
            $"/{_instance.AppId}/instances/{_instance.Id}/process/next",
            status,
            "application/problem+json",
            responseBody
        );
        await using var sp = _fixture.BuildServiceProvider();
        await sp.GetRequiredService<IDataService>()
            .InsertJsonObject(new InstanceIdentifier(_instance), PaymentDataTypeId, payment);
        var service = sp.GetRequiredService<IPaymentService>();
        await service.HandlePaymentCompletedWebhook(
            await ReadInstance(sp),
            CreatePaymentConfiguration(),
            payment.PaymentDetails!.PaymentId
        );
    }

    [Theory]
    [InlineData("Task_1", "previous-payment")]
    [InlineData("Task_2", "paymentId")]
    public async Task Webhook_IgnoresAReplacedPaymentOrAnotherTask(string storedTask, string callbackId)
    {
        var payment = CreatePaymentInformation();
        payment.TaskId = storedTask;
        await using var sp = _fixture.BuildServiceProvider();
        await sp.GetRequiredService<IDataService>()
            .InsertJsonObject(new InstanceIdentifier(_instance), PaymentDataTypeId, payment);
        var before = await ReadInstance(sp);
        var service = sp.GetRequiredService<IPaymentService>();

        await service.HandlePaymentCompletedWebhook(before, CreatePaymentConfiguration(), callbackId);

        Assert.Equal(before.Metadata, (await ReadInstance(sp)).Metadata);
        Assert.Empty(_fixture.FakeHttpMessageHandler.RequestResponses);
    }

    [Fact]
    public async Task Webhook_OpenCheckoutDoesNotWriteOrConfirm()
    {
        var payment = CreatePaymentInformation();
        payment.TaskId = "Task_1";
        SetupPaymentProcessor(payment.OrderDetails);
        _fixture
            .Mock<IPaymentProcessor>()
            .Setup(p => p.GetPaymentStatus(It.IsAny<Instance>(), payment.PaymentDetails!.PaymentId, 0, null))
            .ReturnsAsync((PaymentStatus.Created, payment.PaymentDetails!))
            .Verifiable(Times.Once());
        await using var sp = _fixture.BuildServiceProvider();
        await sp.GetRequiredService<IDataService>()
            .InsertJsonObject(new InstanceIdentifier(_instance), PaymentDataTypeId, payment);
        var before = await ReadInstance(sp);
        var service = sp.GetRequiredService<IPaymentService>();

        await service.HandlePaymentCompletedWebhook(
            before,
            CreatePaymentConfiguration(),
            payment.PaymentDetails!.PaymentId
        );

        Assert.Equal(before.Metadata, (await ReadInstance(sp)).Metadata);
        Assert.Empty(_fixture.FakeHttpMessageHandler.RequestResponses);
        _fixture.VerifyMocks();
    }

    [Fact]
    public async Task StartPayment_StagesTheCheckoutEvenIfThePayerDisconnects()
    {
        var order = CreateOrderDetails();
        var details = CreatePaymentDetails();
        using var cts = new CancellationTokenSource();
        SetupPaymentProcessor(order);
        _fixture
            .Mock<IPaymentProcessor>()
            .Setup(p => p.StartPayment(_instance, order, Language, cts.Token))
            .ReturnsAsync(() =>
            {
                cts.Cancel();
                return details;
            });
        await using var sp = _fixture.BuildServiceProvider();
        var data = await PaymentData(sp);
        await sp.GetRequiredService<IPaymentService>()
            .StartPayment(data, CreatePaymentConfiguration(), Language, cts.Token);
        await data.SaveChanges(data.GetDataElementChanges(false), requireInstanceVersion: true);
        var (_, stored) = await sp.GetRequiredService<IDataService>()
            .GetByType<PaymentInformation>(_instance, PaymentDataTypeId);
        Assert.Equal(details.PaymentId, stored?.PaymentDetails?.PaymentId);
    }

    private async Task<InstanceDataUnitOfWork> PaymentData(WrappedServiceProvider sp)
    {
        var fetched = await sp.GetRequiredService<IInstanceClientWithStorageMetadata>()
            .GetInstanceWithStorageMetadata(_instance);
        return await sp.GetRequiredService<InstanceDataUnitOfWorkInitializer>()
            .Init(_instance, fetched.Metadata, "Task_1", Language);
    }

    private static PaymentInformation CreatePaymentInformation()
    {
        return new PaymentInformation
        {
            TaskId = "taskId",
            Status = PaymentStatus.Created,
            OrderDetails = new OrderDetails
            {
                PaymentProcessorId = "paymentProcessorId",
                Currency = "NOK",
                OrderLines = [],
                Receiver = new PaymentReceiver(),
            },
            PaymentDetails = CreatePaymentDetails(),
        };
    }

    private static PaymentDetails CreatePaymentDetails() =>
        new() { RedirectUrl = "Redirect URL", PaymentId = "paymentId" };

    private static OrderDetails CreateOrderDetails()
    {
        return new OrderDetails()
        {
            PaymentProcessorId = "paymentProcessorId",
            Currency = "NOK",
            OrderLines =
            [
                new PaymentOrderLine
                {
                    Id = "001",
                    Name = "Fee",
                    PriceExVat = 1000,
                    VatPercent = 25,
                },
            ],
            Receiver = new PaymentReceiver(),
        };
    }

    private static ValidAltinnPaymentConfiguration CreatePaymentConfiguration()
    {
        return new AltinnPaymentConfiguration
        {
            PaymentDataType = PaymentDataTypeId,
            PaymentReceiptPdfDataType = "paymentReceiptPdf",
        }.Validate();
    }
}
