using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Internal.Process.Elements.AltinnExtensionProperties;

namespace Altinn.App.Core.Tests.Features.Payment;

public class AltinnPaymentConfigurationTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public void Validation_ThrowsException_When_PaymentDataType_Is_Invalid(string? paymentDataType)
    {
        AltinnPaymentConfiguration paymentConfiguration = new() { PaymentDataType = paymentDataType };

        var action = () => paymentConfiguration.Validate();

        Assert.ThrowsAny<ApplicationConfigException>(() => action());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public void Validation_ThrowsException_When_PaymentReceiptPdfDataType_Is_Invalid(string? paymentReceiptPdfDataType)
    {
        AltinnPaymentConfiguration paymentConfiguration = new()
        {
            PaymentDataType = "paymentDataType",
            PaymentReceiptPdfDataType = paymentReceiptPdfDataType,
        };

        var action = () => paymentConfiguration.Validate();

        Assert.ThrowsAny<ApplicationConfigException>(() => action());
    }

    [Fact]
    public void Validation_Succeeds()
    {
        var paymentDataType = "paymentDataType";
        var paymentReceiptPdfDataType = "paymentReceiptPdfDataType";
        AltinnPaymentConfiguration paymentConfiguration = new()
        {
            PaymentDataType = paymentDataType,
            PaymentReceiptPdfDataType = paymentReceiptPdfDataType,
        };

        Assert.Equal(paymentDataType, paymentConfiguration.PaymentDataType);
        Assert.Equal(paymentReceiptPdfDataType, paymentConfiguration.PaymentReceiptPdfDataType);

        var validPaymentConfiguration = paymentConfiguration.Validate();
        Assert.Equal(paymentDataType, validPaymentConfiguration.PaymentDataType);
        Assert.Equal(paymentReceiptPdfDataType, validPaymentConfiguration.PaymentReceiptPdfDataType);
    }
}
