#nullable disable
using Altinn.App.Core.Features.Validation.Default;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Models;
using Altinn.App.Core.Models.Validation;
using Altinn.App.Tests.Common.Mocks;
using Altinn.Platform.Storage.Interface.Models;
using FluentAssertions;
using Moq;

namespace Altinn.App.Core.Tests.Features.Validators.Default;

public class DefaultTaskValidatorTests
{
    private const string AppId = "tdd/test";
    private const string UnlimitedTaskId = "UnlimitedTask";
    private const string OneRequiredElementTaskId = "OneRequiredElement";
    private const string UnlimitedDataType = "UnlimitedDataId";
    private const string OneRequiredDataType = "OneRequiredDataId";

    private readonly ApplicationMetadata _applicationMetadata = new(AppId)
    {
        DataTypes = new List<DataType>()
        {
            new()
            {
                Id = UnlimitedDataType,
                TaskIds = [UnlimitedTaskId],
                MaxCount = 0,
                MinCount = 0,
            },
            new()
            {
                Id = OneRequiredDataType,
                TaskIds = [OneRequiredElementTaskId],
                MinCount = 1,
                MaxCount = 1,
            },
        },
    };

    private readonly Instance _instance = new Instance()
    {
        Id = $"1234/{Guid.NewGuid()}",
        AppId = AppId,
        Data = new List<DataElement>(),
    };

    private readonly FakeAppFiles _appMetadataMock = new();
    private readonly DefaultTaskValidator _sut;

    public DefaultTaskValidatorTests()
    {
        _appMetadataMock.SetApplicationMetadata(_applicationMetadata);
        _sut = new DefaultTaskValidator(_appMetadataMock);
    }

    [Fact]
    public async Task UnknownTask_NoData_ReturnsNoErrors()
    {
        var issues = await _sut.ValidateTask(_instance, "unknownTask", null);
        issues.Should().BeEmpty();
    }

    [Fact]
    public async Task UnknownTask_UnknownData_ReturnsNoErrors()
    {
        _instance.Data.Add(new DataElement { DataType = "unknownDataType" });
        var issues = await _sut.ValidateTask(_instance, "unknownTask", null);
        issues.Should().BeEmpty();
    }

    [Fact]
    public async Task UnlimitedTask_NoData_ReturnsNoErrors()
    {
        var issues = await _sut.ValidateTask(_instance, UnlimitedTaskId, null);
        issues.Should().BeEmpty();
    }

    [Fact]
    public async Task UnlimitedTask_100Data_ReturnsNoErrors()
    {
        for (var i = 0; i < 100; i++)
        {
            _instance.Data.Add(new DataElement { DataType = UnlimitedDataType });
        }

        var issues = await _sut.ValidateTask(_instance, UnlimitedTaskId, null);
        issues.Should().BeEmpty();
    }

    [Fact]
    public async Task OneRequired_TheOneRequired_ReturnsNoErrors()
    {
        _instance.Data.Add(new() { DataType = OneRequiredDataType });
        var issues = await _sut.ValidateTask(_instance, OneRequiredElementTaskId, null);
        issues.Should().BeEmpty();
    }

    [Fact]
    public async Task OneRequired_NoData_ReturnsError()
    {
        var issues = await _sut.ValidateTask(_instance, OneRequiredElementTaskId, null);
        var issue = issues.Should().ContainSingle().Which;
        issue.Code.Should().Be("TooFewDataElementsOfType");
        issue.Severity.Should().Be(ValidationIssueSeverity.Error);
        issue.Field.Should().BeNull();
        issue.CustomTextKey.Should().Be("validation_errors.too_few_data_elements");
        issue
            .CustomTextParameters.Should()
            .BeEquivalentTo(new Dictionary<string, string> { ["minCount"] = "1", ["dataType"] = OneRequiredDataType });
    }

    [Fact]
    public async Task OneRequired_2Data_ReturnsError()
    {
        _instance.Data.Add(new() { DataType = OneRequiredDataType });
        _instance.Data.Add(new() { DataType = OneRequiredDataType });
        var issues = await _sut.ValidateTask(_instance, OneRequiredElementTaskId, null);
        var issue = issues.Should().ContainSingle().Which;
        issue.Code.Should().Be("TooManyDataElementsOfType");
        issue.Severity.Should().Be(ValidationIssueSeverity.Error);
        issue.Field.Should().BeNull();
        issue.CustomTextKey.Should().Be("validation_errors.too_many_data_elements");
        issue
            .CustomTextParameters.Should()
            .BeEquivalentTo(new Dictionary<string, string> { ["maxCount"] = "1", ["dataType"] = OneRequiredDataType });
    }

    [Theory]
    [InlineData("Task_1", true)]
    [InlineData("Task_2", true)]
    [InlineData(OneRequiredElementTaskId, false)]
    public async Task OneRequiredInSeveralTasks_NoData_ReturnsErrorOnlyAtThoseTasks(string taskId, bool expectError)
    {
        _applicationMetadata.DataTypes.Add(
            new()
            {
                Id = "SharedDataId",
                TaskIds = ["Task_1", "Task_2"],
                MinCount = 1,
                MaxCount = 1,
            }
        );

        var issues = await _sut.ValidateTask(_instance, taskId, null);

        issues
            .Where(i => i.CustomTextParameters?.GetValueOrDefault("dataType") == "SharedDataId")
            .Select(i => i.Code)
            .Should()
            .BeEquivalentTo(expectError ? ["TooFewDataElementsOfType"] : Array.Empty<string>());
    }
}
