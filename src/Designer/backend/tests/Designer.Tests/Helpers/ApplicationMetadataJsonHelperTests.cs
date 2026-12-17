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
    [InlineData("""{ "status": "1" }""")]
    public void GetStatus_WithoutAKnownStatus_ReturnsNull(string json)
    {
        Assert.Null(ApplicationMetadataJsonHelper.GetStatus(json));
    }

    [Theory]
    [InlineData("""{ "id": "ttd/app" }""")]
    [InlineData("""{ "status": null }""")]
    public void TryGetStatus_WithoutAStatus_ReadsNoStatus(string json)
    {
        Assert.True(ApplicationMetadataJsonHelper.TryGetStatus(json, out AppStatus? status, out string value));
        Assert.Null(status);
        Assert.Null(value);
    }

    [Theory]
    [InlineData("""{ "status": "Deprecated" }""", AppStatus.Deprecated)]
    [InlineData("""{ "status": "withdrawn" }""", AppStatus.Withdrawn)]
    public void TryGetStatus_WithAKnownStatus_ReadsIt(string json, AppStatus expectedStatus)
    {
        Assert.True(ApplicationMetadataJsonHelper.TryGetStatus(json, out AppStatus? status, out _));
        Assert.Equal(expectedStatus, status);
    }

    [Theory]
    [InlineData("""{ "id": "ttd/app", "Status": "Completed" }""", AppStatus.Completed)]
    [InlineData("""{ "Id": "ttd/app", "status": "Completed" }""", AppStatus.Completed)]
    [InlineData("""{ "id": "ttd/app", "Status": "Withdrawn", "status": "Completed" }""", AppStatus.Completed)]
    public void TryGetStatus_FindsTheStatusInAnyCase(string json, AppStatus expectedStatus)
    {
        Assert.True(ApplicationMetadataJsonHelper.TryGetStatus(json, out AppStatus? status, out _));
        Assert.Equal(expectedStatus, status);
    }

    [Theory]
    [InlineData("""{ "id": "ttd/app", "Status": "Done" }""", """{"id":"ttd/app","Status":"Completed"}""")]
    [InlineData("""{ "Id": "ttd/app", "status": "Done" }""", """{"Id":"ttd/app","status":"Completed"}""")]
    [InlineData("""{ "id": "ttd/app" }""", """{"id":"ttd/app","status":"Completed"}""")]
    [InlineData("""{ "Id": "ttd/app" }""", """{"Id":"ttd/app","Status":"Completed"}""")]
    [InlineData(
        """{ "id": "ttd/app", "Status": "Done", "status": "Withdrawn" }""",
        """{"id":"ttd/app","status":"Completed"}"""
    )]
    public void SetStatus_ReplacesTheStatusInTheCaseTheFileHasIt(string json, string expectedJson)
    {
        Assert.Equal(expectedJson, ApplicationMetadataJsonHelper.SetStatus(json, AppStatus.Completed));
    }

    [Theory]
    [InlineData("""{ "status": "Done" }""", "Done")]
    [InlineData("""{ "status": "1" }""", "1")]
    [InlineData("""{ "status": 1 }""", "1")]
    [InlineData("""{ "status": true }""", "true")]
    [InlineData("""{ "status": { "value": "Completed" } }""", """{"value":"Completed"}""")]
    [InlineData("""{ "id": "ttd/app", "Status": "Done", "status": "Completed" }""", "Done")]
    public void TryGetStatus_WithAnUnknownStatus_ReturnsFalseWithTheValue(string json, string expectedValue)
    {
        Assert.False(ApplicationMetadataJsonHelper.TryGetStatus(json, out AppStatus? status, out string value));
        Assert.Null(status);
        Assert.Equal(expectedValue, value);
    }
}
