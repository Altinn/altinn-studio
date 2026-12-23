using System.Text.Json;
using Altinn.App.Api.Extensions;
using Altinn.App.Core.Internal.Data;
using Altinn.Platform.Storage.Interface.Models;
using Microsoft.AspNetCore.Mvc;
using Moq;

namespace Altinn.App.Api.Tests.Extensions;

public class InstanceExtensionsTest
{
    [Fact]
    public async Task WithOnlyAccessibleDataElements_ReturnsOnlyAccessibleDataElements()
    {
        // Arrange
        var instance = new Instance
        {
            Id = "12345/7e5a1c41-04d0-4133-8a4e-c9130565cb23",
            Data =
            [
                new DataElement { Id = "1", DataType = "accessible" },
                new DataElement { Id = "2", DataType = "accessible" },
                new DataElement { Id = "3", DataType = "inaccessible" },
            ],
        };

        var mockDataElementAccessChecker = new Mock<IDataElementAccessChecker>();
        mockDataElementAccessChecker
            .Setup(checker => checker.GetReaderProblem(It.IsAny<Instance>(), It.IsAny<DataElement>()))
            .ReturnsAsync(
                (Instance _, DataElement dataElement) =>
                {
                    return dataElement.DataType switch
                    {
                        "accessible" => null,
                        _ => new ProblemDetails(),
                    };
                }
            );

        // Act
        var result = await instance.WithOnlyAccessibleDataElements(mockDataElementAccessChecker.Object);

        // Assert
        Assert.Equal("12345/7e5a1c41-04d0-4133-8a4e-c9130565cb23", result.Id);
        Assert.Same(instance.Data[0], result.Data[0]);
        Assert.Equivalent(
            new[]
            {
                new DataElement { Id = "1", DataType = "accessible" },
                new DataElement { Id = "2", DataType = "accessible" },
            },
            result.Data
        );
    }

    [Fact]
    public async Task WithOnlyAccessibleDataElements_KeepsEverythingElse_AndLeavesTheOriginalAlone()
    {
        var instance = new Instance
        {
            Id = "12345/7e5a1c41-04d0-4133-8a4e-c9130565cb23",
            AppId = "ttd/app",
            Org = "ttd",
            InstanceOwner = new InstanceOwner { PartyId = "12345" },
            SelfLinks = new ResourceLinks { Apps = "https://ttd.apps.altinn.no/ttd/app" },
            DueBefore = new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc),
            VisibleAfter = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            Process = new ProcessState { StartEvent = "StartEvent" },
            Status = new InstanceStatus { IsArchived = true },
            CompleteConfirmations = [new CompleteConfirmation { StakeholderId = "ttd" }],
            Data = [new DataElement { Id = "1", DataType = "inaccessible" }],
            PresentationTexts = new Dictionary<string, string> { ["title"] = "text" },
            DataValues = new Dictionary<string, string> { ["key"] = "value" },
            Created = new DateTime(2025, 12, 1, 0, 0, 0, DateTimeKind.Utc),
            CreatedBy = "1337",
            LastChanged = new DateTime(2025, 12, 2, 0, 0, 0, DateTimeKind.Utc),
            LastChangedBy = "1338",
        };
        string before = JsonSerializer.Serialize(instance);
        var accessChecker = new Mock<IDataElementAccessChecker>();
        accessChecker
            .Setup(checker => checker.GetReaderProblem(It.IsAny<Instance>(), It.IsAny<DataElement>()))
            .ReturnsAsync(new ProblemDetails());

        Instance result = await instance.WithOnlyAccessibleDataElements(accessChecker.Object);

        Assert.Empty(result.Data);
        Assert.Equal(before, JsonSerializer.Serialize(instance));

        result.Data = instance.Data;
        Assert.Equal(before, JsonSerializer.Serialize(result));
    }
}
