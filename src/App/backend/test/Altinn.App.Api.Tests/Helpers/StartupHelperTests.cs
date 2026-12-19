using Altinn.App.Api.Helpers;
using Altinn.App.Api.Tests.TestStubs;

namespace Altinn.App.Api.Tests.Helpers;

public class StartupHelperTests
{
    [Fact]
    public void GetApplicationId_returns_id_from_applicaitonmetadata()
    {
        var appId = StartupHelper.GetApplicationId();
        Assert.Equal("xunit/test-app", appId);
    }

    [Fact]
    public void IncludeXmlComments_calls_delegate_function_with_expected_values()
    {
        var testDouble = new SwaggerIncludeXmlCommentsTestDouble();
        StartupHelper.IncludeXmlComments(testDouble.IncludeXmlCommentsTestDouble);
        Assert.Single(testDouble.GetStrings());
        Assert.Single(testDouble.GetBools());
        Assert.Equal(
            [
                // $"{AppContext.BaseDirectory}Altinn.App.Api.Tests.xml", // Tests does not generate XML documentation
                $"{AppContext.BaseDirectory}Altinn.App.Api.xml",
            ],
            testDouble.GetStrings()
        );
        Assert.Equal([false], testDouble.GetBools());
    }

    [Fact]
    public void IncludeXmlComments_discards_exceptions()
    {
        var testDouble = new SwaggerIncludeXmlCommentsTestDouble();
        StartupHelper.IncludeXmlComments(testDouble.IncludeXmlCommentsFailingTestDouble);
        Assert.Empty(testDouble.GetStrings());
        Assert.Empty(testDouble.GetBools());
    }
}
