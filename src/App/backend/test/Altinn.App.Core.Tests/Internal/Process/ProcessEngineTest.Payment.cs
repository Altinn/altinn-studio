using System.Text.Json;
using Altinn.App.Core.Constants;
using Altinn.App.Core.Features;
using Altinn.App.Core.Features.Payment.Models;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Internal.Data;
using Altinn.App.Core.Internal.Process;
using Altinn.App.Core.Internal.Process.Elements.AltinnExtensionProperties;
using Altinn.App.Core.Internal.Texts;
using Altinn.App.Core.Models.Process;
using Altinn.App.Core.Models.Validation;
using Altinn.Platform.Storage.Interface.Models;
using Moq;

namespace Altinn.App.Core.Tests.Internal.Process;

public sealed partial class ProcessEngineTest
{
    [Theory]
    [InlineData("Task_1", PaymentStatus.Created)]
    [InlineData("Task_1", PaymentStatus.Cancelled)]
    [InlineData("Task_1", PaymentStatus.Failed)]
    [InlineData("Task_2", PaymentStatus.Paid)]
    [InlineData("Task_2", PaymentStatus.Skipped)]
    public async Task Next_RequiresACompletedPaymentForThisTask_WithoutDisclosingItsStatus(
        string paymentTaskId,
        PaymentStatus status
    )
    {
        await using var fixture = Fixture.Create();
        Guid id = Guid.NewGuid();
        var request = PaymentRequest(
            fixture,
            new DataElement
            {
                Id = id.ToString(),
                DataType = "payment",
                BlobVersionId = "version1",
            }
        );
        var payment = new PaymentInformation
        {
            TaskId = paymentTaskId,
            Status = status,
            OrderDetails = new OrderDetails
            {
                PaymentProcessorId = "processor",
                Receiver = new PaymentReceiver(),
                Currency = "NOK",
                OrderLines = [],
            },
        };
        fixture
            .Mock<IDataClientWithStorageMetadata>()
            .Setup(client =>
                client.GetDataBytesWithExpectedBlobVersionId(
                    _instanceOwnerPartyId,
                    _instanceGuid,
                    id,
                    StorageAuthenticationMethod.ServiceOwner(),
                    "version1",
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(JsonSerializer.SerializeToUtf8Bytes(payment));
        fixture
            .Mock<ITranslationService>()
            .Setup(service => service.TranslateTextKey("validation_errors.payment_not_completed", "en", null))
            .ReturnsAsync("The payment is not complete.");

        ProcessChangeResult result = await fixture.ProcessEngine.Next(request);

        Assert.Equal(ProcessErrorType.Conflict, result.ErrorType);
        var issue = Assert.Single(result.ValidationIssues ?? []);
        Assert.Equal("PaymentNotCompleted", issue.Code);
        Assert.Equal("The payment is not complete.", issue.Description);
        Assert.Null(issue.CustomTextParameters);
    }

    [Fact]
    public async Task Next_RefusesMultiplePaymentsEvenWhenOrdinaryValidationSucceeds()
    {
        await using var fixture = Fixture.Create();
        var request = PaymentRequest(
            fixture,
            new DataElement { Id = Guid.NewGuid().ToString(), DataType = "payment" },
            new DataElement { Id = Guid.NewGuid().ToString(), DataType = "payment" }
        );
        fixture
            .Mock<ITranslationService>()
            .Setup(service =>
                service.TranslateTextKey(
                    "validation_errors.too_many_data_elements",
                    "en",
                    It.IsAny<Dictionary<string, string>>()
                )
            )
            .ReturnsAsync("Too many payments.");

        ProcessChangeResult result = await fixture.ProcessEngine.Next(request);

        Assert.Equal(ProcessErrorType.Conflict, result.ErrorType);
        Assert.Equal(
            ValidationIssueCodes.InstanceCodes.TooManyDataElementsOfType,
            Assert.Single(result.ValidationIssues ?? []).Code
        );
    }

    private static ProcessNextRequest PaymentRequest(Fixture fixture, params DataElement[] elements)
    {
        var instance = CreateTask1Instance();
        instance.Process.CurrentTask.AltinnTaskType = AltinnTaskTypes.Payment;
        instance.Data.AddRange(elements);
        fixture
            .Mock<IAppMetadata>()
            .Object.ApplicationMetadata.DataTypes.Add(new DataType { Id = "payment", ActionRequiredToRead = "pay" });
        fixture
            .Mock<IProcessReader>()
            .Setup(reader => reader.GetAltinnTaskExtension("Task_1"))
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
        return new ProcessNextRequest
        {
            Instance = instance,
            InstanceVersions = _storageVersions,
            User = CreateUserClaimsPrincipal(),
            Action = "confirm",
            Language = "en",
        };
    }
}
