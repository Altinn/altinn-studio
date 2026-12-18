using Altinn.App.Core.Features.Payment.Models;
using Altinn.App.Core.Features.Payment.Processors.Nets;
using Altinn.App.Core.Features.Payment.Processors.Nets.Models;

namespace Altinn.App.Core.Tests.Features.Payment.Providers.Nets;

public class NetsMapperTests
{
    [Fact]
    public void MapPayerDetails_ValidConsumer_ReturnsPayer()
    {
        // Arrange
        var consumer = new NetsConsumer
        {
            Company = new NetsCompany
            {
                Name = "Firmanavn",
                RegistrationNumber = "123456789",
                ContactDetails = new NetsContactDetails
                {
                    FirstName = "Ola",
                    LastName = "Normann",
                    Email = "ola.normann@example.com",
                    PhoneNumber = new NetsPhoneNumber { Prefix = "+47", Number = "12345678" },
                },
            },
            PrivatePerson = new NetsPrivatePerson
            {
                FirstName = "Kari",
                LastName = "Normann",
                Email = "ola.normann@example.com",
                PhoneNumber = new NetsPhoneNumber { Prefix = "+47", Number = "87654321" },
            },
            ShippingAddress = new NetsAddress
            {
                ReceiverLine = "Ola Normann",
                AddressLine1 = "Gate 1",
                AddressLine2 = "Adresselinje 1",
                PostalCode = "1234",
                City = "By",
                Country = "Land",
            },
            BillingAddress = new NetsAddress
            {
                ReceiverLine = "Kari Normann",
                AddressLine1 = "Gate 2",
                AddressLine2 = "Adresselinje 2",
                PostalCode = "5678",
                City = "By",
                Country = "Land",
            },
        };

        // Act
        Payer? result = NetsMapper.MapPayerDetails(consumer);

        // Assert
        Assert.NotNull(result);
        Assert.NotNull(result!.Company);
        Assert.Equal("Firmanavn", result.Company!.Name);
        Assert.Equal("123456789", result.Company.OrganizationNumber);
        Assert.NotNull(result.Company.ContactPerson);
        Assert.Equal("Ola", result.Company.ContactPerson!.FirstName);
        Assert.Equal("Normann", result.Company.ContactPerson.LastName);
        Assert.Equal("ola.normann@example.com", result.Company.ContactPerson.Email);
        Assert.NotNull(result.Company.ContactPerson.PhoneNumber);
        Assert.Equal("+47", result.Company.ContactPerson.PhoneNumber!.Prefix);
        Assert.Equal("12345678", result.Company.ContactPerson.PhoneNumber.Number);

        Assert.NotNull(result.PrivatePerson);
        Assert.Equal("Kari", result.PrivatePerson!.FirstName);
        Assert.Equal("Normann", result.PrivatePerson.LastName);
        Assert.Equal("ola.normann@example.com", result.PrivatePerson.Email);
        Assert.NotNull(result.PrivatePerson.PhoneNumber);
        Assert.Equal("+47", result.PrivatePerson.PhoneNumber!.Prefix);
        Assert.Equal("87654321", result.PrivatePerson.PhoneNumber.Number);

        Assert.NotNull(result.ShippingAddress);
        Assert.Equal("Ola Normann", result.ShippingAddress!.Name);
        Assert.Equal("Gate 1", result.ShippingAddress.AddressLine1);
        Assert.Equal("Adresselinje 1", result.ShippingAddress.AddressLine2);
        Assert.Equal("1234", result.ShippingAddress.PostalCode);
        Assert.Equal("By", result.ShippingAddress.City);
        Assert.Equal("Land", result.ShippingAddress.Country);

        Assert.NotNull(result.BillingAddress);
        Assert.Equal("Kari Normann", result.BillingAddress!.Name);
        Assert.Equal("Gate 2", result.BillingAddress.AddressLine1);
        Assert.Equal("Adresselinje 2", result.BillingAddress.AddressLine2);
        Assert.Equal("5678", result.BillingAddress.PostalCode);
        Assert.Equal("By", result.BillingAddress.City);
        Assert.Equal("Land", result.BillingAddress.Country);
    }

    [Fact]
    public void MapPayerDetails_ValidPayerCompany_ReturnsNetsConsumer()
    {
        // Arrange
        var payer = new Payer
        {
            Company = new PayerCompany
            {
                Name = "Firmanavn",
                ContactPerson = new PayerPrivatePerson
                {
                    FirstName = "Ola",
                    LastName = "Normann",
                    Email = "ola.normann@example.com",
                    PhoneNumber = new PhoneNumber { Prefix = "+47", Number = "12345678" },
                },
            },
            ShippingAddress = new Address
            {
                Name = "Ola Normann",
                AddressLine1 = "Gate 1",
                AddressLine2 = "Adresselinje 1",
                PostalCode = "1234",
                City = "By",
                Country = "Land",
            },
            BillingAddress = new Address
            {
                Name = "Kari Normann",
                AddressLine1 = "Gate 2",
                AddressLine2 = "Adresselinje 2",
                PostalCode = "5678",
                City = "By",
                Country = "Land",
            },
        };

        // Act
        NetsCheckoutConsumerDetails? result = NetsMapper.MapConsumerDetails(payer);

        // Assert
        Assert.NotNull(result);

        Assert.NotNull(result!.Company);
        Assert.Equal("Firmanavn", result.Company!.Name);
        Assert.NotNull(result.Company.Contact);
        Assert.Equal("Ola", result.Company.Contact!.FirstName);
        Assert.Equal("Normann", result.Company.Contact.LastName);
        Assert.Equal("ola.normann@example.com", result.Email);
        Assert.NotNull(result.PhoneNumber);
        Assert.Equal("+47", result.PhoneNumber!.Prefix);
        Assert.Equal("12345678", result.PhoneNumber.Number);

        Assert.Null(result.PrivatePerson);

        Assert.NotNull(result.ShippingAddress);
        Assert.Equal("Ola Normann", result.ShippingAddress!.ReceiverLine);
        Assert.Equal("Gate 1", result.ShippingAddress.AddressLine1);
        Assert.Equal("Adresselinje 1", result.ShippingAddress.AddressLine2);
        Assert.Equal("1234", result.ShippingAddress.PostalCode);
        Assert.Equal("By", result.ShippingAddress.City);
        Assert.Equal("Land", result.ShippingAddress.Country);

        Assert.NotNull(result.BillingAddress);
        Assert.Equal("Kari Normann", result.BillingAddress!.ReceiverLine);
        Assert.Equal("Gate 2", result.BillingAddress.AddressLine1);
        Assert.Equal("Adresselinje 2", result.BillingAddress.AddressLine2);
        Assert.Equal("5678", result.BillingAddress.PostalCode);
        Assert.Equal("By", result.BillingAddress.City);
        Assert.Equal("Land", result.BillingAddress.Country);
    }

    [Fact]
    public void MapPayerDetails_ValidPayerPrivatePerson_ReturnsNetsConsumer()
    {
        // Arrange
        var payer = new Payer
        {
            PrivatePerson = new PayerPrivatePerson
            {
                FirstName = "Kari",
                LastName = "Normann",
                Email = "ola.normann@example.com",
                PhoneNumber = new PhoneNumber { Prefix = "+47", Number = "87654321" },
            },
            ShippingAddress = new Address
            {
                Name = "Ola Normann",
                AddressLine1 = "Gate 1",
                AddressLine2 = "Adresselinje 1",
                PostalCode = "1234",
                City = "By",
                Country = "Land",
            },
            BillingAddress = new Address
            {
                Name = "Kari Normann",
                AddressLine1 = "Gate 2",
                AddressLine2 = "Adresselinje 2",
                PostalCode = "5678",
                City = "By",
                Country = "Land",
            },
        };

        // Act
        NetsCheckoutConsumerDetails? result = NetsMapper.MapConsumerDetails(payer);

        // Assert
        Assert.NotNull(result);

        Assert.Null(result!.Company);

        Assert.NotNull(result.PrivatePerson);
        Assert.Equal("Kari", result.PrivatePerson!.FirstName);
        Assert.Equal("Normann", result.PrivatePerson.LastName);
        Assert.Equal("ola.normann@example.com", result.Email);
        Assert.NotNull(result.PhoneNumber);
        Assert.Equal("+47", result.PhoneNumber!.Prefix);
        Assert.Equal("87654321", result.PhoneNumber.Number);

        Assert.NotNull(result.ShippingAddress);
        Assert.Equal("Ola Normann", result.ShippingAddress!.ReceiverLine);
        Assert.Equal("Gate 1", result.ShippingAddress.AddressLine1);
        Assert.Equal("Adresselinje 1", result.ShippingAddress.AddressLine2);
        Assert.Equal("1234", result.ShippingAddress.PostalCode);
        Assert.Equal("By", result.ShippingAddress.City);
        Assert.Equal("Land", result.ShippingAddress.Country);

        Assert.NotNull(result.BillingAddress);
        Assert.Equal("Kari Normann", result.BillingAddress!.ReceiverLine);
        Assert.Equal("Gate 2", result.BillingAddress.AddressLine1);
        Assert.Equal("Adresselinje 2", result.BillingAddress.AddressLine2);
        Assert.Equal("5678", result.BillingAddress.PostalCode);
        Assert.Equal("By", result.BillingAddress.City);
        Assert.Equal("Land", result.BillingAddress.Country);
    }

    [Fact]
    public void MapPayerDetails_BothCompanyAndPrivatePersonIsSet_ThrowsArgumentException()
    {
        // Arrange
        var payer = new Payer { Company = new PayerCompany(), PrivatePerson = new PayerPrivatePerson() };

        // Act & assert
        Assert.Throws<ArgumentException>(() => NetsMapper.MapConsumerDetails(payer));
    }

    [Fact]
    public void MapConsumerTypes_ValidPayerTypes_ReturnsCorrectConsumerTypes()
    {
        // Arrange
        var payerTypes = new PayerType[] { PayerType.Company, PayerType.Person };

        // Act
        List<string> result = NetsMapper.MapConsumerTypes(payerTypes);

        // Assert
        Assert.Contains("B2B", result);
        Assert.Contains("B2C", result);
    }

    [Fact]
    public void MapInvoiceDetails_ValidNetsInvoiceDetails_ReturnsInvoiceDetails()
    {
        // Arrange
        var netsInvoiceDetails = new NetsInvoiceDetails { InvoiceNumber = "INV123456" };

        // Act
        InvoiceDetails? result = NetsMapper.MapInvoiceDetails(netsInvoiceDetails);

        // Assert
        Assert.NotNull(result);
        Assert.Equal("INV123456", result!.InvoiceNumber);
    }

    [Fact]
    public void MapCardDetails_ValidNetsCardDetails_ReturnsCardDetails()
    {
        // Arrange
        var netsCardDetails = new NetsCardDetails { MaskedPan = "1234********5678", ExpiryDate = "12/25" };

        // Act
        CardDetails? result = NetsMapper.MapCardDetails(netsCardDetails);

        // Assert
        Assert.NotNull(result);
        Assert.Equal("1234********5678", result!.MaskedPan);
        Assert.Equal("12/25", result.ExpiryDate);
    }

    [Fact]
    public void MapAddress_NullAddress_ReturnsNull()
    {
        NetsAddress? address = null;
        Address? result = NetsMapper.MapAddress(address);
        Assert.Null(result);
    }

    [Fact]
    public void MapAddress_ValidAddress_ReturnsMappedAddress()
    {
        // Arrange
        var address = new NetsAddress
        {
            ReceiverLine = "Mottaker",
            AddressLine1 = "Adresselinje 1",
            AddressLine2 = "Adresselinje 2",
            PostalCode = "1234",
            City = "By",
            Country = "Land",
        };

        // Act
        Address? result = NetsMapper.MapAddress(address);

        // Assert
        Assert.NotNull(result);
        Assert.Equal("Mottaker", result!.Name);
        Assert.Equal("Adresselinje 1", result.AddressLine1);
        Assert.Equal("Adresselinje 2", result.AddressLine2);
        Assert.Equal("1234", result.PostalCode);
        Assert.Equal("By", result.City);
        Assert.Equal("Land", result.Country);
    }

    [Fact]
    public void MapPayerDetails_NullConsumer_ReturnsNull()
    {
        NetsConsumer? consumer = null;
        Payer? result = NetsMapper.MapPayerDetails(consumer);
        Assert.Null(result);
    }

    [Fact]
    public void MapConsumerTypes_NullPayerTypes_ReturnsEmptyList()
    {
        PayerType[]? payerTypes = null;
        List<string> result = NetsMapper.MapConsumerTypes(payerTypes);
        Assert.Empty(result);
    }

    [Fact]
    public void MapCardDetails_NullNetsCardDetails_ReturnsNull()
    {
        NetsCardDetails? netsCardDetails = null;
        CardDetails? result = NetsMapper.MapCardDetails(netsCardDetails);
        Assert.Null(result);
    }

    [Fact]
    public void MapInvoiceDetails_NullNetsInvoiceDetails_ReturnsNull()
    {
        NetsInvoiceDetails? netsInvoiceDetails = null;
        InvoiceDetails? result = NetsMapper.MapInvoiceDetails(netsInvoiceDetails);
        Assert.Null(result);
    }
}
