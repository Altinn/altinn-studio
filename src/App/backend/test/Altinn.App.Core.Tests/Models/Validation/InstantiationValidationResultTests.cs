using Altinn.App.Core.Models.Validation;

namespace Altinn.App.Core.Tests.Models.Validation;

public class InstantiationValidationResultTests
{
    [Fact]
    public void ToString_LeavesOutTheValidatorsText()
    {
        var result = new InstantiationValidationResult
        {
            Valid = false,
            Message = "Ola Olsen may not start this form",
            CustomTextKey = "instantiation.rejected",
            CustomTextParameters = new() { ["name"] = "Kari Nordmann" },
        };

        string text = result.ToString();

        Assert.DoesNotContain("Ola Olsen", text);
        Assert.DoesNotContain("Kari Nordmann", text);
    }
}
