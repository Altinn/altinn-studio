using Altinn.Platform.Storage.Interface.Enums;
using Altinn.Studio.Designer.Helpers;
using Xunit;

namespace Designer.Tests.Helpers;

public class ApplicationMetadataJsonHelperTests
{
    [Theory]
    [InlineData("""{ "status": "Completed" }""", AppStatus.Completed)]
    [InlineData("""{ "status": "completed" }""", AppStatus.Completed)]
    [InlineData("""{ "status": "UNDERDEVELOPMENT" }""", AppStatus.UnderDevelopment)]
    [InlineData("""{ "Id": "ttd/app", "Status": "completed" }""", AppStatus.Completed)]
    public void GetStatus_IgnoresTheCaseOfTheValue(string json, AppStatus expectedStatus)
    {
        Assert.Equal(expectedStatus, ApplicationMetadataJsonHelper.GetStatus(json));
    }

    [Theory]
    [InlineData("""{ "id": "ttd/app" }""")]
    [InlineData("""{ "status": "Done" }""")]
    [InlineData("""{ "status": null }""")]
    [InlineData("""{ "status": { "value": "Completed" } }""")]
    public void GetStatus_WithoutAKnownStatus_ReturnsNull(string json)
    {
        Assert.Null(ApplicationMetadataJsonHelper.GetStatus(json));
    }

    [Theory]
    [InlineData(
        """{ "id": "ttd/app", "status": "UnderDevelopment" }""",
        """{ "id": "ttd/app", "status": "Completed" }"""
    )]
    [InlineData("""{ "id": "ttd/app" }""", """{ "id": "ttd/app", "status": "Completed" }""")]
    [InlineData("""{ "Id": "ttd/app" }""", """{ "Id": "ttd/app", "Status": "Completed" }""")]
    [InlineData(
        """{ "id": "ttd/app", "status": "Completed" }""",
        "{\n  \"id\": \"ttd/app\",\n  \"status\": \"Completed\"\n}"
    )]
    public void EqualExceptStatus_WhenOnlyTheStatusOrFormattingDiffers_ReturnsTrue(string json, string otherJson)
    {
        Assert.True(ApplicationMetadataJsonHelper.EqualExceptStatus(json, otherJson));
    }

    [Fact]
    public void EqualExceptStatus_WhenAnotherPropertyDiffers_ReturnsFalse()
    {
        Assert.False(
            ApplicationMetadataJsonHelper.EqualExceptStatus(
                """{ "id": "ttd/app", "status": "Completed" }""",
                """{ "id": "ttd/app", "status": "Completed", "copyInstanceSettings": { "enabled": true } }"""
            )
        );
    }

    [Fact]
    public void SetStatusInRepositoryFile_KeepsTheIndentationAndTheFinalNewline()
    {
        string json = "{\n  \"id\": \"ttd/app\",\n  \"title\": { \"nb\": \"Søknad\" }\n}\n";

        string updated = ApplicationMetadataJsonHelper
            .SetStatusInRepositoryFile(json, AppStatus.Completed)
            .ReplaceLineEndings("\n");

        Assert.Equal(
            "{\n  \"id\": \"ttd/app\",\n  \"title\": {\n    \"nb\": \"Søknad\"\n  },\n  \"status\": \"Completed\"\n}\n",
            updated
        );
    }
}
