#nullable disable
using Altinn.App.Core.Features.Validation.Default;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Models;
using Altinn.App.Core.Models.Validation;
using Altinn.Platform.Storage.Interface.Models;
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

    private readonly Mock<IAppMetadata> _appMetadataMock = new();
    private readonly DefaultTaskValidator _sut;

    public DefaultTaskValidatorTests()
    {
        _appMetadataMock.Setup(a => a.ApplicationMetadata).Returns(_applicationMetadata);
        _sut = new DefaultTaskValidator(_appMetadataMock.Object);
    }

    [Fact]
    public async Task UnknownTask_NoData_ReturnsNoErrors()
    {
        var issues = await _sut.ValidateTask(_instance, "unknownTask", null);
        Assert.Empty(issues);
    }

    [Fact]
    public async Task UnknownTask_UnknownData_ReturnsNoErrors()
    {
        _instance.Data.Add(new DataElement { DataType = "unknownDataType" });
        var issues = await _sut.ValidateTask(_instance, "unknownTask", null);
        Assert.Empty(issues);
    }

    [Fact]
    public async Task UnlimitedTask_NoData_ReturnsNoErrors()
    {
        var issues = await _sut.ValidateTask(_instance, UnlimitedTaskId, null);
        Assert.Empty(issues);
    }

    [Fact]
    public async Task UnlimitedTask_100Data_ReturnsNoErrors()
    {
        for (var i = 0; i < 100; i++)
        {
            _instance.Data.Add(new DataElement { DataType = UnlimitedDataType });
        }

        var issues = await _sut.ValidateTask(_instance, UnlimitedTaskId, null);
        Assert.Empty(issues);
    }

    [Fact]
    public async Task OneRequired_TheOneRequired_ReturnsNoErrors()
    {
        _instance.Data.Add(new() { DataType = OneRequiredDataType });
        var issues = await _sut.ValidateTask(_instance, OneRequiredElementTaskId, null);
        Assert.Empty(issues);
    }

    [Fact]
    public async Task OneRequired_NoData_ReturnsError()
    {
        var issues = await _sut.ValidateTask(_instance, OneRequiredElementTaskId, null);
        var issue = Assert.Single(issues);
        Assert.Equal("TooFewDataElementsOfType", issue.Code);
        Assert.Equal(ValidationIssueSeverity.Error, issue.Severity);
        Assert.Null(issue.Field);
        Assert.Equal("validation_errors.too_few_data_elements", issue.CustomTextKey);
        Assert.Equivalent(
            new Dictionary<string, string> { ["minCount"] = "1", ["dataType"] = OneRequiredDataType },
            issue.CustomTextParameters,
            strict: true
        );
    }

    [Fact]
    public async Task OneRequired_2Data_ReturnsError()
    {
        _instance.Data.Add(new() { DataType = OneRequiredDataType });
        _instance.Data.Add(new() { DataType = OneRequiredDataType });
        var issues = await _sut.ValidateTask(_instance, OneRequiredElementTaskId, null);
        var issue = Assert.Single(issues);
        Assert.Equal("TooManyDataElementsOfType", issue.Code);
        Assert.Equal(ValidationIssueSeverity.Error, issue.Severity);
        Assert.Null(issue.Field);
        Assert.Equal("validation_errors.too_many_data_elements", issue.CustomTextKey);
        Assert.Equivalent(
            new Dictionary<string, string> { ["maxCount"] = "1", ["dataType"] = OneRequiredDataType },
            issue.CustomTextParameters,
            strict: true
        );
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

        Assert.Equivalent(
            expectError ? ["TooFewDataElementsOfType"] : Array.Empty<string>(),
            issues
                .Where(i => i.CustomTextParameters?.GetValueOrDefault("dataType") == "SharedDataId")
                .Select(i => i.Code),
            strict: true
        );
    }
}
