using Altinn.App.Core.Features;
using Altinn.App.Core.Features.Validation.Default;
using Altinn.App.Core.Internal.Data;
using Altinn.App.Core.Internal.Storage;
using Altinn.App.Core.Internal.Validation;
using Altinn.App.Core.Models.Validation;
using Altinn.Platform.Storage.Interface.Models;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Xunit.Abstractions;

namespace Altinn.App.Core.Tests.LayoutExpressions.FullTests.CleanDataAccessor;

/// <summary>
/// The expression validator runs on the data without hidden data, and its issues are moved to the rows the user sees
/// </summary>
public class TestExpressionValidatorCleanData(ITestOutputHelper outputHelper)
{
    private const string BadName = "bad";

    private const string ValidationConfig = """
        {
          "validations": {
            "MainTitle": ["bad"],
            "KeptTitle": ["bad"],
            "MainComponentGroup.Name": ["bad"]
          },
          "definitions": {
            "bad": {
              "message": "bad is not allowed",
              "severity": "error",
              "condition": ["equals", ["dataModel", ["argv", 0]], "bad"]
            }
          }
        }
        """;

    [Fact]
    public async Task HiddenRowsAreSkipped_AndIssuesPointToTheRowsTheUserSees()
    {
        // Row 1 is hidden, so the validator sees row 5 at index 4 and rows 10 and 11 at 9 and 10. Its issues are moved
        // back to the rows the user sees.
        List<MainModel.MainComponentGroupItem?> rows = [.. Enumerable.Range(0, 12).Select(i => Row($"row{i}"))];
        rows[1] = Row(BadName, hidden: true);
        rows[5] = Row(BadName);
        rows[10] = Row(BadName);
        rows[11] = Row(BadName);

        var issues = await Validate(new MainModel { MainComponentGroup = rows });

        Assert.Equal(
            ["MainComponentGroup[5].Name", "MainComponentGroup[10].Name", "MainComponentGroup[11].Name"],
            issues.Select(i => i.Field)
        );
    }

    [Fact]
    public async Task HiddenFieldIsSkipped_AndDataKeptWhileHiddenIsValidated()
    {
        // MainTitle and KeptTitle are hidden by the same expression, but KeptTitle has removeWhenHidden: false, so its
        // value is stored and validated
        var issues = await Validate(
            new MainModel
            {
                HideMainTitle = true,
                MainTitle = BadName,
                KeptTitle = BadName,
            }
        );

        var issue = Assert.Single(issues);
        Assert.Equal("KeptTitle", issue.Field);
        Assert.Equal("bad is not allowed", issue.CustomTextKey);
    }

    private async Task<List<ValidationIssueWithSource>> Validate(MainModel data)
    {
        var fixture = await DataAccessorFixture.CreateAsync(
            [new("mainLayout", typeof(MainModel), MaxCount: 1), new("subLayout", typeof(SubModel), MaxCount: 0)],
            outputHelper
        );
        fixture.AddFormData(data);
        fixture
            .AppResourcesMock.Setup(a => a.GetValidationConfiguration("mainLayout_dataType"))
            .Returns(ValidationConfig);
        fixture.AppResourcesMock.Setup(a => a.GetValidationConfiguration("subLayout_dataType")).Returns((string?)null);
        fixture
            .DataElementAccessCheckerMock.Setup(c => c.CanRead(It.IsAny<Instance>(), It.IsAny<DataType>()))
            .ReturnsAsync(true);
        fixture.ServiceCollection.AddTransient<IValidator, ExpressionValidator>();
        await using var serviceProvider = fixture.BuildServiceProvider();
        var dataMutator = await serviceProvider
            .GetRequiredService<InstanceDataUnitOfWorkInitializer>()
            .Init(fixture.Instance, StorageVersionMetadata.Empty, DataAccessorFixture.TaskId, "es");

        var issues = await serviceProvider
            .GetRequiredService<IValidationService>()
            .ValidateInstanceAtTask(dataMutator, DataAccessorFixture.TaskId, [], null);
        return issues.Where(i => i.Source == ValidationIssueSources.Expression).ToList();
    }

    private static MainModel.MainComponentGroupItem Row(string name, bool hidden = false) =>
        new() { Name = name, HideRow = hidden };
}
