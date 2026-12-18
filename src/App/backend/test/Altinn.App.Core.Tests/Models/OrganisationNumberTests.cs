#nullable disable
using Altinn.App.Core.Models;

namespace Altinn.App.Core.Tests.Models;

public class OrganizationNumberTests
{
    private static readonly string[] _validOrganizationNumbers = IdentificationNumberProvider
        .OrganizationNumbers
        .ValidOrganizationNumbers;

    private static readonly string[] _invalidOrganizationNumbers = IdentificationNumberProvider
        .OrganizationNumbers
        .InvalidOrganizationNumbers;

    [Fact]
    public void Parse_ValidNumber_ShouldReturnOrganizationNumber()
    {
        foreach (var validOrgNumber in _validOrganizationNumbers)
        {
            var orgNumber = OrganizationNumber.Parse(validOrgNumber);
            var orgNumberLocal = orgNumber.Get(OrganizationNumberFormat.Local);
            var orgNumberInternational = orgNumber.Get(OrganizationNumberFormat.International);

            Assert.Equal(validOrgNumber, orgNumberLocal);
            Assert.Equal($"0192:{validOrgNumber}", orgNumberInternational);
        }
    }

    [Fact]
    public void Parse_InvalidNumber_ShouldThrowFormatException()
    {
        foreach (var invalidOrgNumber in _invalidOrganizationNumbers)
        {
            Action act = () => OrganizationNumber.Parse(invalidOrgNumber);
            Assert.ThrowsAny<FormatException>(act);
        }
    }

    [Fact]
    public void Equals_SameNumber_ShouldReturnTrue()
    {
        // Arrange
        var stringValueLocal = _validOrganizationNumbers[0];
        var stringValueInternational = $"0192:{stringValueLocal}";
        var number1 = OrganizationNumber.Parse(stringValueLocal);
        var number2 = OrganizationNumber.Parse(stringValueLocal);

        // Act
        bool result1 = number1.Equals(number2);
        bool result2 = number1 == number2;
        bool result3 = number1 != number2;
        bool result4 = number1.Equals(stringValueLocal);
        bool result5 = number1 == stringValueLocal;
        bool result6 = number1 != stringValueLocal;
        bool result7 = number1.Equals(stringValueInternational);
        bool result8 = number1 == stringValueInternational;
        bool result9 = number1 != stringValueInternational;
        bool result10 = stringValueLocal == number1;
        bool result11 = stringValueLocal != number1;
        bool result12 = stringValueInternational == number1;
        bool result13 = stringValueInternational != number1;

        // Assert
        Assert.True(result1);
        Assert.True(result2);
        Assert.False(result3);
        Assert.True(result4);
        Assert.True(result5);
        Assert.False(result6);
        Assert.True(result7);
        Assert.True(result8);
        Assert.False(result9);
        Assert.True(result10);
        Assert.False(result11);
        Assert.True(result12);
        Assert.False(result13);
    }

    [Fact]
    public void Equals_DifferentNumber_ShouldReturnFalse()
    {
        // Arrange
        var stringValue1 = _validOrganizationNumbers[0];
        var stringValue2 = _validOrganizationNumbers[1];
        var number1 = OrganizationNumber.Parse(stringValue1);
        var number2 = OrganizationNumber.Parse(stringValue2);

        // Act
        bool result1 = number1.Equals(number2);
        bool result2 = number1 == number2;
        bool result3 = number1 != number2;
        bool result4 = number1.Equals(stringValue2);
        bool result5 = number1 == stringValue2;
        bool result6 = number1 != stringValue2;

        // Assert
        Assert.False(result1);
        Assert.False(result2);
        Assert.True(result3);
        Assert.False(result4);
        Assert.False(result5);
        Assert.True(result6);
    }

    [Fact]
    public void ToString_ShouldReturnLocalFormat()
    {
        // Arrange
        var rawLocal = _validOrganizationNumbers[0];
        var number = OrganizationNumber.Parse(rawLocal);

        // Act
        var stringified1 = number.ToString();
        var stringified2 = $"{number}";

        // Assert
        Assert.Equal(rawLocal, stringified1);
        Assert.Equal(rawLocal, stringified2);
    }
}
