using Altinn.App.Core.Features;
using Altinn.App.Core.Internal.Data;
using Altinn.App.Core.Internal.Storage;
using Altinn.App.Core.Internal.Validation;
using Altinn.App.Core.Models;
using Altinn.App.Core.Models.Validation;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;

namespace Altinn.App.Core.Tests.LayoutExpressions.FullTests.CleanDataAccessor;

/// <summary>
/// A validator that runs on data without hidden rows reports issues by the index of the row in that data. The user sees
/// every row, so the issues must be moved to the index of the same row in the original data.
/// </summary>
public class TestCleanDataRowIssues(ITestOutputHelper outputHelper)
{
    private const string BadName = "bad";

    [Fact]
    public async Task Full_IssueInRowAfterHiddenRows_PointsToOriginalRow()
    {
        // Rows 1 and 10 are hidden. Natural ordering matters with 11 rows or more: removing row 1 before row 10 would
        // delete the original row 11 instead of row 10.
        var rows = Enumerable.Range(0, 12).Select(i => Row($"row{i}")).ToList();
        rows[1] = Row("row1", hidden: true);
        rows[10] = Row("row10", hidden: true);
        rows[11] = Row(BadName);
        var validator = new BadNameValidator();
        await using var test = await TestSetup.Create(outputHelper, rows, validator);

        var issues = await test.ValidationService.ValidateInstanceAtTask(
            test.DataMutator,
            DataAccessorFixture.TaskId,
            [],
            null
        );

        // The validator saw the hidden rows deleted, and the original row 11 last
        Assert.Equal(
            Enumerable.Range(0, 12).Where(i => i is not 1 and not 10).Select(i => i == 11 ? BadName : $"row{i}"),
            validator.LastNames
        );
        var issue = Assert.Single(issues, i => i.Source == validator.ValidationSource);
        Assert.Equal("MainComponentGroup[11].Name", issue.Field);
        Assert.Equal(test.DataElementId, issue.DataElementId);
        // The row indexes are not mapped, so the issue is shown by its field
        Assert.Null(issue.RowIndexes);
        Assert.Null(issue.ComponentId);

        // The issues the validator returned are not changed
        var validatorIssue = Assert.Single(validator.LastIssues!);
        Assert.Equal("MainComponentGroup[9].Name", validatorIssue.Field);
        Assert.Equal([9], validatorIssue.RowIndexes);
    }

    [Fact]
    public async Task Full_NoHiddenRows_IssueKeepsFieldAndRowIndexes()
    {
        var validator = new BadNameValidator();
        await using var test = await TestSetup.Create(outputHelper, [Row("row0"), Row(BadName)], validator);

        var issues = await test.ValidationService.ValidateInstanceAtTask(
            test.DataMutator,
            DataAccessorFixture.TaskId,
            [],
            null
        );

        var issue = Assert.Single(issues, i => i.Source == validator.ValidationSource);
        Assert.Equal("MainComponentGroup[1].Name", issue.Field);
        Assert.Equal([1], issue.RowIndexes);
    }

    [Fact]
    public async Task Incremental_RowHidden_ValidatorRunsAgainAndIssueKeepsItsRow()
    {
        var validator = new BadNameValidator { RelevantChanges = false };
        await using var test = await TestSetup.Create(outputHelper, [Row("row0"), Row(BadName)], validator);

        // Hiding row 0 moves the row with the issue to index 0 in the cleaned data. The cleaned values the validator
        // reads are the same, so it reports no relevant changes, but its issue would otherwise keep index 1.
        var row0 = (await test.Model()).MainComponentGroup?[0];
        Assert.NotNull(row0);
        row0.HideRow = true;
        var result = await test.ValidateIncremental();

        var pair = Assert.Single(result, p => p.Source == validator.ValidationSource);
        var issue = Assert.Single(pair.Issues);
        Assert.Equal("MainComponentGroup[1].Name", issue.Field);
        Assert.Null(issue.RowIndexes);
        Assert.Equal([BadName], validator.LastNames);
    }

    [Fact]
    public async Task Incremental_SameRowsHidden_ValidatorDecidesIfItRuns()
    {
        var validator = new BadNameValidator { RelevantChanges = false };
        await using var test = await TestSetup.Create(
            outputHelper,
            [Row("row0", hidden: true), Row(BadName)],
            validator
        );

        (await test.Model()).MainTitle = "changed";
        var result = await test.ValidateIncremental();

        Assert.DoesNotContain(result, p => p.Source == validator.ValidationSource);
        Assert.Null(validator.LastNames);
    }

    [Fact]
    public async Task Full_OnlyLastRowsHidden_IssueKeepsItsRowIndexes()
    {
        // Deleting the last rows moves no row the user sees, so the issue keeps its rows
        var validator = new BadNameValidator();
        await using var test = await TestSetup.Create(
            outputHelper,
            [Row(BadName), Row("row1", hidden: true), Row("row2", hidden: true)],
            validator
        );

        var issues = await test.ValidationService.ValidateInstanceAtTask(
            test.DataMutator,
            DataAccessorFixture.TaskId,
            [],
            null
        );

        var issue = Assert.Single(issues, i => i.Source == validator.ValidationSource);
        Assert.Equal("MainComponentGroup[0].Name", issue.Field);
        Assert.Equal([0], issue.RowIndexes);
        Assert.Equal("mainComponentInput", issue.ComponentId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Incremental_LastRowOrGroupHidden_ValidatorDecidesIfItRuns(bool hideGroup)
    {
        // Hiding the last row, or the whole group, moves no other row, so issues need no new rows
        var validator = new BadNameValidator { RelevantChanges = false };
        await using var test = await TestSetup.Create(outputHelper, [Row(BadName), Row("row1")], validator);

        var model = await test.Model();
        if (hideGroup)
        {
            model.HideMainComponentGroup = true;
        }
        else
        {
            var row1 = model.MainComponentGroup?[1];
            Assert.NotNull(row1);
            row1.HideRow = true;
        }
        var result = await test.ValidateIncremental();

        Assert.DoesNotContain(result, p => p.Source == validator.ValidationSource);
        Assert.Null(validator.LastNames);
    }

    [Fact]
    public async Task CleanAccessor_GetDeletedRowsCannotBeChanged()
    {
        await using var test = await TestSetup.Create(
            outputHelper,
            [Row("row0", hidden: true), Row("row1")],
            new BadNameValidator()
        );

        var deletedRows = await test.DataMutator.GetCleanAccessor().GetDeletedRows();

        // A caller that casts the set cannot change the rows the accessor maps issues with
        var set = Assert.IsAssignableFrom<ISet<Altinn.App.Core.Models.Layout.DataReference>>(deletedRows);
        Assert.Throws<NotSupportedException>(set.Clear);
    }

    [Fact]
    public async Task Full_UncheckedCheckboxRowsAreDeleted_IssueKeepsItsRow()
    {
        // Group-backed Checkboxes with a checked binding keep unchecked rows in the data, but hide them
        var data = new CheckboxModel
        {
            Items =
            [
                new() { Name = "a", Selected = false },
                new() { Name = "b", Selected = true },
                new() { Name = BadName, Selected = true },
            ],
        };
        var validator = new CheckboxBadNameValidator();
        await using var test = await TestSetup.Create(
            outputHelper,
            [new("checkboxLayout", typeof(CheckboxModel), MaxCount: 1)],
            data,
            validator
        );

        var issues = await test.ValidationService.ValidateInstanceAtTask(
            test.DataMutator,
            DataAccessorFixture.TaskId,
            [],
            null
        );

        Assert.Equal(["b", BadName], validator.LastNames);
        var issue = Assert.Single(issues, i => i.Source == validator.ValidationSource);
        Assert.Equal("Items[2].Name", issue.Field);
    }

    [Fact]
    public async Task Full_RowHiddenInAnotherDataElement_RowIndexesRemoved()
    {
        // The rows of a component can be in any data element of the task, so a row hidden in a subform can have moved
        // them too
        var validator = new ComponentOnlyValidator();
        var fixture = await DataAccessorFixture.CreateAsync(
            [new("mainLayout", typeof(MainModel), MaxCount: 1), new("subLayout", typeof(SubModel), MaxCount: 0)],
            outputHelper
        );
        fixture.AddFormData(new MainModel { MainComponentGroup = [Row("main0"), Row(BadName)] });
        fixture.AddFormData(
            new SubModel { SubComponentGroup = [new() { Name = "sub0", HideRow = true }, new() { Name = "sub1" }] }
        );
        fixture.ServiceCollection.AddSingleton<IValidator>(validator);
        await using var serviceProvider = fixture.BuildServiceProvider();
        var dataMutator = await serviceProvider
            .GetRequiredService<InstanceDataUnitOfWorkInitializer>()
            .Init(fixture.Instance, StorageVersionMetadata.Empty, DataAccessorFixture.TaskId, "nb");

        var issues = await serviceProvider
            .GetRequiredService<IValidationService>()
            .ValidateInstanceAtTask(dataMutator, DataAccessorFixture.TaskId, [], null);

        var issue = Assert.Single(issues, i => i.Source == validator.ValidationSource);
        Assert.Null(issue.DataElementId);
        Assert.Equal("mainComponentInput", issue.ComponentId);
        Assert.Null(issue.RowIndexes);
    }

    [Fact]
    public async Task CleanAccessor_MapsFieldsBetweenCleanAndOriginalData()
    {
        await using var test = await TestSetup.Create(
            outputHelper,
            [Row("row0", hidden: true), Row("row1"), Row("row2", hidden: true), Row("row3")],
            new BadNameValidator()
        );
        var dataElement = new DataElementIdentifier(test.DataElementId);
        var clean = test.DataMutator.GetCleanAccessor();

        var deletedRows = await clean.GetDeletedRows();

        Assert.Equal(
            ["MainComponentGroup[0]", "MainComponentGroup[2]"],
            deletedRows.Where(r => r.DataElementIdentifier == dataElement).Select(r => r.Field).Order()
        );
        Assert.Equal(
            "MainComponentGroup[3].Name",
            await clean.ToOriginalField(dataElement, "MainComponentGroup[1].Name")
        );
        Assert.Equal("MainComponentGroup[1].Name", await clean.ToCleanField(dataElement, "MainComponentGroup[3].Name"));
        Assert.Null(await clean.ToCleanField(dataElement, "MainComponentGroup[2].Name"));
        Assert.Same(test.DataMutator, clean.GetOriginalAccessor());
    }

    private static MainModel.MainComponentGroupItem Row(string name, bool hidden = false) =>
        new() { Name = name, HideRow = hidden };

    private sealed class TestSetup : IAsyncDisposable
    {
        private readonly ServiceProvider _serviceProvider;

        private TestSetup(ServiceProvider serviceProvider, InstanceDataUnitOfWork dataMutator)
        {
            _serviceProvider = serviceProvider;
            DataMutator = dataMutator;
        }

        public InstanceDataUnitOfWork DataMutator { get; }

        public IValidationService ValidationService => _serviceProvider.GetRequiredService<IValidationService>();

        public string DataElementId => DataMutator.Instance.Data.Single().Id;

        public static Task<TestSetup> Create(
            ITestOutputHelper outputHelper,
            List<MainModel.MainComponentGroupItem> rows,
            IValidator validator
        ) =>
            Create(
                outputHelper,
                [new("mainLayout", typeof(MainModel), MaxCount: 1), new("subLayout", typeof(SubModel), MaxCount: 0)],
                new MainModel { MainComponentGroup = [.. rows] },
                validator
            );

        public static async Task<TestSetup> Create(
            ITestOutputHelper outputHelper,
            List<DataAccessorFixture.LayoutSetSpec> layoutSets,
            object data,
            IValidator validator
        )
        {
            var fixture = await DataAccessorFixture.CreateAsync(layoutSets, outputHelper);
            fixture.AddFormData(data);
            fixture.ServiceCollection.AddSingleton(validator);
            var serviceProvider = fixture.BuildServiceProvider();
            var dataMutator = await serviceProvider
                .GetRequiredService<InstanceDataUnitOfWorkInitializer>()
                .Init(fixture.Instance, StorageVersionMetadata.Empty, DataAccessorFixture.TaskId, "nb");
            return new TestSetup(serviceProvider, dataMutator);
        }

        public Task<List<ValidationSourcePair>> ValidateIncremental() =>
            ValidationService.ValidateIncrementalFormData(
                DataMutator,
                DataAccessorFixture.TaskId,
                DataMutator.GetDataElementChanges(initializeAltinnRowId: false),
                []
            );

        public async Task<MainModel> Model()
        {
            var model = await DataMutator.GetFormData<MainModel>();
            Assert.NotNull(model);
            return model;
        }

        public ValueTask DisposeAsync() => _serviceProvider.DisposeAsync();
    }

    /// <summary>
    /// Reports each row named <see cref="BadName"/>, by its index in the data it gets.
    /// </summary>
    private sealed class BadNameValidator : IValidator
    {
        public bool RelevantChanges { get; init; } = true;

        public string ComponentId { get; init; } = "mainComponentInput";

        public List<string?>? LastNames { get; private set; }

        public List<ValidationIssue>? LastIssues { get; private set; }

        public string TaskId => "*";

        public string ValidationSource => "BadName";

        public bool NoIncrementalValidation => false;

        public bool ShouldRunAfterRemovingHiddenData => true;

        public Task<bool> HasRelevantChanges(
            IInstanceDataAccessor dataAccessor,
            string taskId,
            DataElementChanges changes
        ) => Task.FromResult(RelevantChanges);

        public async Task<List<ValidationIssue>> Validate(
            IInstanceDataAccessor dataAccessor,
            string taskId,
            string? language
        )
        {
            var dataElement = dataAccessor.Instance.Data.Single();
            var model = (MainModel)await dataAccessor.GetFormData(dataElement);
            var rows = model.MainComponentGroup ?? [];
            LastNames = rows.Select(r => r?.Name).ToList();
            LastIssues = rows.Select((row, index) => (row, index))
                .Where(r => r.row?.Name == BadName)
                .Select(r => new ValidationIssue
                {
                    Severity = ValidationIssueSeverity.Error,
                    Code = "bad-name",
                    Field = $"MainComponentGroup[{r.index}].Name",
                    ComponentId = ComponentId,
                    RowIndexes = [r.index],
                    DataElementId = dataElement.Id,
                })
                .ToList();
            return LastIssues;
        }
    }

    /// <summary>
    /// Reports each main form row named <see cref="BadName"/> only by its component and row index, without a data
    /// element, by the index in the data it gets.
    /// </summary>
    private sealed class ComponentOnlyValidator : IValidator
    {
        public string TaskId => "*";

        public string ValidationSource => "ComponentOnly";

        public bool NoIncrementalValidation => false;

        public bool ShouldRunAfterRemovingHiddenData => true;

        public Task<bool> HasRelevantChanges(
            IInstanceDataAccessor dataAccessor,
            string taskId,
            DataElementChanges changes
        ) => Task.FromResult(true);

        public async Task<List<ValidationIssue>> Validate(
            IInstanceDataAccessor dataAccessor,
            string taskId,
            string? language
        )
        {
            var model = await dataAccessor.GetFormData<MainModel>();
            var rows = model?.MainComponentGroup ?? [];
            return rows.Select((row, index) => (row, index))
                .Where(r => r.row?.Name == BadName)
                .Select(r => new ValidationIssue
                {
                    Severity = ValidationIssueSeverity.Error,
                    Code = "bad-name",
                    ComponentId = "mainComponentInput",
                    RowIndexes = [r.index],
                })
                .ToList();
        }
    }

    /// <summary>
    /// Reports each item named <see cref="BadName"/> on its field, by the index in the data it gets.
    /// </summary>
    private sealed class CheckboxBadNameValidator : IValidator
    {
        public List<string?>? LastNames { get; private set; }

        public string TaskId => "*";

        public string ValidationSource => "CheckboxBadName";

        public bool NoIncrementalValidation => false;

        public bool ShouldRunAfterRemovingHiddenData => true;

        public Task<bool> HasRelevantChanges(
            IInstanceDataAccessor dataAccessor,
            string taskId,
            DataElementChanges changes
        ) => Task.FromResult(true);

        public async Task<List<ValidationIssue>> Validate(
            IInstanceDataAccessor dataAccessor,
            string taskId,
            string? language
        )
        {
            var dataElement = dataAccessor.Instance.Data.Single();
            var model = (CheckboxModel)await dataAccessor.GetFormData(dataElement);
            var rows = model.Items ?? [];
            LastNames = rows.Select(r => r?.Name).ToList();
            return rows.Select((row, index) => (row, index))
                .Where(r => r.row?.Name == BadName)
                .Select(r => new ValidationIssue
                {
                    Severity = ValidationIssueSeverity.Error,
                    Code = "bad-name",
                    Field = $"Items[{r.index}].Name",
                    DataElementId = dataElement.Id,
                })
                .ToList();
        }
    }
}
