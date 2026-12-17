using Altinn.App.Core.Features;
using Altinn.App.Core.Internal.Data;
using Altinn.App.Core.Internal.Storage;
using Altinn.App.Core.Internal.Validation;
using Altinn.App.Core.Models;
using Altinn.App.Core.Models.Validation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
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
        Assert.Equal([11], issue.RowIndexes);
        Assert.Equal("mainComponentInput", issue.ComponentId);

        // The issues the validator returned are not changed
        var validatorIssue = Assert.Single(validator.LastIssues!);
        Assert.Equal("MainComponentGroup[9].Name", validatorIssue.Field);
        Assert.Equal([9], validatorIssue.RowIndexes);
    }

    [Fact]
    public async Task Full_TextTranslatedInTheRowAfterMapping()
    {
        // The text reads the name in the issue's row. Before the mapping, the row would be the hidden row 0.
        var validator = new BadNameValidator { TextKey = "validation.rowName" };
        await using var test = await TestSetup.Create(
            outputHelper,
            [Row("row0", hidden: true), Row(BadName)],
            validator
        );

        var issues = await test.ValidationService.ValidateInstanceAtTask(
            test.DataMutator,
            DataAccessorFixture.TaskId,
            [],
            null
        );

        var issue = Assert.Single(issues, i => i.Source == validator.ValidationSource);
        Assert.Equal([1], issue.RowIndexes);
        Assert.Equal($"Navnet {BadName} er ugyldig", issue.Description);
    }

    [Fact]
    public async Task Full_FieldOnlyIssue_TextTranslatedInTheRowOfTheField()
    {
        // Without a component and row indexes, the text reads the name in the row of the issue's field
        var validator = new BadNameValidator
        {
            ComponentId = null,
            WithoutRowIndexes = true,
            TextKey = "validation.rowName",
        };
        await using var test = await TestSetup.Create(
            outputHelper,
            [Row("row0", hidden: true), Row(BadName)],
            validator
        );

        var issues = await test.ValidationService.ValidateInstanceAtTask(
            test.DataMutator,
            DataAccessorFixture.TaskId,
            [],
            null
        );

        var issue = Assert.Single(issues, i => i.Source == validator.ValidationSource);
        Assert.Equal("MainComponentGroup[1].Name", issue.Field);
        Assert.Equal($"Navnet {BadName} er ugyldig", issue.Description);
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
        Assert.Equal([1], issue.RowIndexes);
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
    public async Task Full_AnotherTaskFolderWithTheSameDataType_IssueStaysInTheTasksLayout()
    {
        // otherTaskLayout is another task's folder with the main form's data type, not a subform of this task, so an
        // issue in the main form's data element is in this task's layout
        var validator = new BadNameValidator();
        await using var test = await TestSetup.Create(
            outputHelper,
            [
                new("mainLayout", typeof(MainModel), MaxCount: 1),
                new("subLayout", typeof(SubModel), MaxCount: 0),
                new("otherTaskLayout", typeof(MainModel), MaxCount: 1, DataTypeId: "mainLayout_dataType"),
            ],
            new MainModel { MainComponentGroup = [Row("row0", hidden: true), Row(BadName)] },
            validator
        );

        var issues = await test.ValidationService.ValidateInstanceAtTask(
            test.DataMutator,
            DataAccessorFixture.TaskId,
            [],
            null
        );

        var issue = Assert.Single(issues, i => i.Source == validator.ValidationSource);
        Assert.Equal("mainComponentInput", issue.ComponentId);
        Assert.Equal([1], issue.RowIndexes);
        Assert.Empty(test.Errors());
    }

    [Fact]
    public async Task Full_UnknownComponent_IssueShownByField()
    {
        var validator = new BadNameValidator { ComponentId = "notInTheLayout" };
        await using var test = await TestSetup.Create(
            outputHelper,
            [Row("row0", hidden: true), Row(BadName)],
            validator
        );

        var issues = await test.ValidationService.ValidateInstanceAtTask(
            test.DataMutator,
            DataAccessorFixture.TaskId,
            [],
            null
        );

        // The row indexes can't be mapped without the component, so the issue is shown on its field instead
        var issue = Assert.Single(issues, i => i.Source == validator.ValidationSource);
        Assert.Equal("MainComponentGroup[1].Name", issue.Field);
        Assert.Null(issue.RowIndexes);
        Assert.Null(issue.ComponentId);
        var error = Assert.Single(test.Errors());
        Assert.Contains("Validator BadName", error);
        Assert.Contains("component 'notInTheLayout' is not in the layout of mainLayout", error);
    }

    [Fact]
    public async Task Full_RowIndexesDontMatchTheGroups_ComponentAndRowIndexesRemovedWithoutHiddenRows()
    {
        // The component is in a repeating group, so it needs a row index, also when no rows are hidden
        var validator = new BadNameValidator { WithoutRowIndexes = true };
        await using var test = await TestSetup.Create(outputHelper, [Row("row0"), Row(BadName)], validator);

        var issues = await test.ValidationService.ValidateInstanceAtTask(
            test.DataMutator,
            DataAccessorFixture.TaskId,
            [],
            null
        );

        var issue = Assert.Single(issues, i => i.Source == validator.ValidationSource);
        Assert.Equal("MainComponentGroup[1].Name", issue.Field);
        Assert.Null(issue.RowIndexes);
        Assert.Null(issue.ComponentId);
        var error = Assert.Single(test.Errors());
        Assert.Contains(
            "component 'mainComponentInput' is in 1 repeating groups, but the issue has 0 row indexes",
            error
        );
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Full_GroupBoundToAnotherDataType_RowsMappedInThatDataElement(bool withDataElementId)
    {
        // The group in the task's layout binds to the rows of another data type, so the rows are mapped past the rows
        // deleted there, whether the issue names the task's data element or none
        var validator = new ExtraBadNameValidator { WithDataElementId = withDataElementId };
        var fixture = await DataAccessorFixture.CreateAsync(
            [new("crossLayout", typeof(CrossModel), MaxCount: 1), new("extraLayout", typeof(ExtraModel), MaxCount: 1)],
            outputHelper
        );
        fixture.AddFormData(new CrossModel());
        fixture.AddFormData(
            new ExtraModel { Rows = [new() { Name = "row0", HideRow = true }, new() { Name = BadName }] }
        );
        fixture.ServiceCollection.AddSingleton<IValidator>(validator);
        await using var serviceProvider = fixture.BuildServiceProvider();
        var dataMutator = await serviceProvider
            .GetRequiredService<InstanceDataUnitOfWorkInitializer>()
            .Init(fixture.Instance, StorageVersionMetadata.Empty, DataAccessorFixture.TaskId, "nb");

        var issues = await serviceProvider
            .GetRequiredService<IValidationService>()
            .ValidateInstanceAtTask(dataMutator, DataAccessorFixture.TaskId, [], null);

        Assert.Equal([BadName], validator.LastNames);
        var issue = Assert.Single(issues, i => i.Source == validator.ValidationSource);
        Assert.Equal("extraName", issue.ComponentId);
        Assert.Equal([1], issue.RowIndexes);
        Assert.DoesNotContain(
            serviceProvider.GetFakeLogCollector().GetSnapshot(),
            record => record.Level == LogLevel.Error
        );
    }

    [Fact]
    public async Task Full_NestedGroups_RowIndexesMappedInEachGroup()
    {
        // Outer row 0 and inner row 0 of outer row 1 are hidden. Page 2 is hidden, so no other group shows the rows.
        var data = new NestedModel
        {
            HidePage2 = true,
            Outer =
            [
                Outer("outer0", hidden: true, Inner(BadName)),
                Outer("outer1", hidden: false, Inner("inner0", hidden: true), Inner(BadName)),
                Outer(BadName, hidden: false),
            ],
        };
        var validator = new NestedBadNameValidator();
        await using var test = await TestSetup.Create(outputHelper, NestedLayout, data, validator);

        var issues = await test.ValidationService.ValidateInstanceAtTask(
            test.DataMutator,
            DataAccessorFixture.TaskId,
            [],
            null
        );

        issues = issues.Where(i => i.Source == validator.ValidationSource).ToList();
        var outerIssue = Assert.Single(issues, i => i.ComponentId == "outerName");
        Assert.Equal("Outer[2].Name", outerIssue.Field);
        Assert.Equal([2], outerIssue.RowIndexes);
        var innerIssue = Assert.Single(issues, i => i.ComponentId == "innerName");
        Assert.Null(innerIssue.Field);
        Assert.Equal([1, 1], innerIssue.RowIndexes);
        // A component in rowsAfter of the inner group is shown once for each outer row, not in an inner row
        var summaryIssue = Assert.Single(issues, i => i.ComponentId == "innerSummary");
        Assert.Equal([2], summaryIssue.RowIndexes);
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
    public async Task Full_RowHiddenInOneOfTwoGroups_IsNotDeletedAndIndexesStay()
    {
        // Outer row 0 is hidden in outerGroup, but shown in outerOverview on page 2, so it is not deleted
        var data = new NestedModel
        {
            HidePage2 = false,
            Outer =
            [
                Outer("outer0", hidden: true),
                Outer("outer1", hidden: false, Inner("inner0", hidden: true), Inner(BadName)),
                Outer(BadName, hidden: false),
            ],
        };
        var validator = new NestedBadNameValidator();
        await using var test = await TestSetup.Create(outputHelper, NestedLayout, data, validator);

        var issues = await test.ValidationService.ValidateInstanceAtTask(
            test.DataMutator,
            DataAccessorFixture.TaskId,
            [],
            null
        );

        issues = issues.Where(i => i.Source == validator.ValidationSource).ToList();
        var outerIssue = Assert.Single(issues, i => i.ComponentId == "outerName");
        Assert.Equal("Outer[2].Name", outerIssue.Field);
        Assert.Equal([2], outerIssue.RowIndexes);
        var innerIssue = Assert.Single(issues, i => i.ComponentId == "innerName");
        Assert.Equal([1, 1], innerIssue.RowIndexes);
    }

    [Fact]
    public async Task Full_IssueInSubformRow_RowIndexesMappedInSubformLayout()
    {
        // The main layout also has a group whose rows are counted from 0, with a hidden row. The subform issue must be
        // mapped with the rows hidden in its own data element.
        var validator = new SubformBadNameValidator();
        var fixture = await DataAccessorFixture.CreateAsync(
            [new("mainLayout", typeof(MainModel), MaxCount: 1), new("subLayout", typeof(SubModel), MaxCount: 0)],
            outputHelper
        );
        fixture.AddFormData(
            new MainModel { MainComponentGroup = [Row("main0", hidden: true), Row("main1"), Row("main2")] }
        );
        fixture.AddFormData(
            new SubModel
            {
                SubComponentGroup =
                [
                    new() { Name = "sub0" },
                    new() { Name = "sub1", HideRow = true },
                    new() { Name = BadName },
                ],
            }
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
        Assert.Equal("subComponentInput", issue.ComponentId);
        Assert.Equal([2], issue.RowIndexes);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task Full_SubformComponentWithoutDataElement_RowsMappedWhenTheSubformHasOneDataElement(
        int subformCount
    )
    {
        // The component is only in the subform. Its rows can be mapped when the instance has one subform data element.
        var validator = new SubformBadNameValidator { WithoutDataElementId = true };
        var fixture = await DataAccessorFixture.CreateAsync(
            [new("mainLayout", typeof(MainModel), MaxCount: 1), new("subLayout", typeof(SubModel), MaxCount: 0)],
            outputHelper
        );
        fixture.AddFormData(new MainModel());
        // Other subforms without the bad name
        for (var i = 1; i < subformCount; i++)
        {
            fixture.AddFormData(new SubModel { SubComponentGroup = [new() { Name = "other" }] });
        }
        fixture.AddFormData(
            new SubModel { SubComponentGroup = [new() { Name = "sub0", HideRow = true }, new() { Name = BadName }] }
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
        var errors = serviceProvider
            .GetFakeLogCollector()
            .GetSnapshot()
            .Where(record => record.Level == LogLevel.Error)
            .Select(record => record.Message)
            .ToList();
        if (subformCount == 1)
        {
            Assert.Equal("subComponentInput", issue.ComponentId);
            Assert.Equal([1], issue.RowIndexes);
            Assert.Empty(errors);
        }
        else
        {
            // Which subform's rows the issue is on is unknown
            Assert.Null(issue.ComponentId);
            Assert.Null(issue.RowIndexes);
            var error = Assert.Single(errors);
            Assert.Contains("component 'subComponentInput' is in subform subLayout, but the issue has no", error);
        }
    }

    [Fact]
    public async Task Full_TextInSubform_DefaultDataModelIsTheSubform()
    {
        // In a subform, dataModel.default is the subform's data model, as in the frontend, not the main form's
        var validator = new SubformBadNameValidator { TextKey = "validation.subRowName" };
        var fixture = await DataAccessorFixture.CreateAsync(
            [new("mainLayout", typeof(MainModel), MaxCount: 1), new("subLayout", typeof(SubModel), MaxCount: 0)],
            outputHelper
        );
        fixture.AddFormData(new MainModel());
        fixture.AddFormData(
            new SubModel { SubComponentGroup = [new() { Name = "sub0", HideRow = true }, new() { Name = BadName }] }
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
        Assert.Equal([1], issue.RowIndexes);
        Assert.Equal($"Underskjemaet {BadName} er ugyldig", issue.Description);
    }

    [Fact]
    public async Task CleanAccessor_TranslateTextKeyWithContext_Throws()
    {
        await using var test = await TestSetup.Create(
            outputHelper,
            [Row("row0", hidden: true), Row(BadName)],
            new BadNameValidator()
        );
        var clean = test.DataMutator.GetCleanAccessor();
        var context = new Altinn.App.Core.Models.Expressions.ComponentContext(
            clean,
            null,
            [0],
            new DataElementIdentifier(test.DataElementId)
        );

        // The rows of the context could be rows of the cleaned or of the original data
        await Assert.ThrowsAsync<NotSupportedException>(() => clean.TranslateTextKey("validation.rowName", context));
        // Without a context, there are no rows to mix up
        Assert.NotNull(await clean.TranslateTextKey("validation.rowName"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Full_ComponentWithoutDataElement_RowsCountedInTheTasksDataElement(bool hideMainRow)
    {
        // A component without a data element is in the layout of the task, whose rows are counted in the main form's
        // data. Rows hidden there are mapped past, and rows hidden in a subform don't move them.
        var validator = new ComponentOnlyValidator();
        var fixture = await DataAccessorFixture.CreateAsync(
            [new("mainLayout", typeof(MainModel), MaxCount: 1), new("subLayout", typeof(SubModel), MaxCount: 0)],
            outputHelper
        );
        fixture.AddFormData(new MainModel { MainComponentGroup = [Row("main0", hidden: hideMainRow), Row(BadName)] });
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
        // The issue is on the original row 1 either way: past the hidden main row, or where it was
        Assert.Equal([1], issue.RowIndexes);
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

    private static readonly List<DataAccessorFixture.LayoutSetSpec> NestedLayout =
    [
        new("nestedLayout", typeof(NestedModel), MaxCount: 1),
    ];

    private static NestedModel.OuterRow Outer(string name, bool hidden, params NestedModel.InnerRow[] inner) =>
        new()
        {
            Name = name,
            HideRow = hidden,
            Inner = [.. inner],
        };

    private static NestedModel.InnerRow Inner(string name, bool hidden = false) =>
        new() { Name = name, HideRow = hidden };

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

        public IEnumerable<string> Errors() =>
            _serviceProvider
                .GetFakeLogCollector()
                .GetSnapshot()
                .Where(record => record.Level == LogLevel.Error)
                .Select(record => record.Message);

        public ValueTask DisposeAsync() => _serviceProvider.DisposeAsync();
    }

    /// <summary>
    /// Reports each row named <see cref="BadName"/>, by its index in the data it gets.
    /// </summary>
    private sealed class BadNameValidator : IValidator
    {
        public bool RelevantChanges { get; init; } = true;

        public string? ComponentId { get; init; } = "mainComponentInput";

        public bool WithoutRowIndexes { get; init; }

        public string? TextKey { get; init; }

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
                    RowIndexes = WithoutRowIndexes ? null : [r.index],
                    CustomTextKey = TextKey,
                    DataElementId = dataElement.Id,
                })
                .ToList();
            return LastIssues;
        }
    }

    /// <summary>
    /// Reports each outer row named <see cref="BadName"/> on its field, and each inner row named
    /// <see cref="BadName"/> only by its component and row indexes, by the indexes in the data it gets.
    /// </summary>
    private sealed class NestedBadNameValidator : IValidator
    {
        public string TaskId => "*";

        public string ValidationSource => "NestedBadName";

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
            var model = (NestedModel)await dataAccessor.GetFormData(dataElement);
            List<ValidationIssue> issues = [];
            var outerRows = model.Outer ?? [];
            for (var outer = 0; outer < outerRows.Count; outer++)
            {
                if (outerRows[outer]?.Name == BadName)
                {
                    issues.Add(Issue("outerName", [outer], $"Outer[{outer}].Name", dataElement.Id));
                    issues.Add(Issue("innerSummary", [outer], null, dataElement.Id));
                }

                var innerRows = outerRows[outer]?.Inner ?? [];
                for (var inner = 0; inner < innerRows.Count; inner++)
                {
                    if (innerRows[inner]?.Name == BadName)
                    {
                        issues.Add(Issue("innerName", [outer, inner], null, dataElement.Id));
                    }
                }
            }

            return issues;
        }

        private static ValidationIssue Issue(
            string componentId,
            int[] rowIndexes,
            string? field,
            string dataElementId
        ) =>
            new()
            {
                Severity = ValidationIssueSeverity.Error,
                Code = "bad-name",
                Field = field,
                ComponentId = componentId,
                RowIndexes = rowIndexes,
                DataElementId = dataElementId,
            };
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
    /// Reports each row of <see cref="ExtraModel"/> named <see cref="BadName"/> by the component in the task's layout
    /// that shows it, by the index in the data it gets.
    /// </summary>
    private sealed class ExtraBadNameValidator : IValidator
    {
        public bool WithDataElementId { get; init; }

        public List<string?>? LastNames { get; private set; }

        public string TaskId => "*";

        public string ValidationSource => "ExtraBadName";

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
            var taskDataElement = dataAccessor.GetDataElementsForType("crossLayout_dataType").Single();
            var model = await dataAccessor.GetFormData<ExtraModel>();
            var rows = model?.Rows ?? [];
            LastNames = rows.Select(r => r?.Name).ToList();
            return rows.Select((row, index) => (row, index))
                .Where(r => r.row?.Name == BadName)
                .Select(r => new ValidationIssue
                {
                    Severity = ValidationIssueSeverity.Error,
                    Code = "bad-name",
                    ComponentId = "extraName",
                    RowIndexes = [r.index],
                    DataElementId = WithDataElementId ? taskDataElement.Id : null,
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

    /// <summary>
    /// Reports each subform row named <see cref="BadName"/> only by its component and row index, by the index in the
    /// data it gets.
    /// </summary>
    private sealed class SubformBadNameValidator : IValidator
    {
        public string? TextKey { get; init; }

        public bool WithoutDataElementId { get; init; }

        public string TaskId => "*";

        public string ValidationSource => "SubformBadName";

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
            List<ValidationIssue> issues = [];
            foreach (var dataElement in dataAccessor.Instance.Data)
            {
                if (await dataAccessor.GetFormData(dataElement) is not SubModel model)
                {
                    continue;
                }

                var rows = model.SubComponentGroup ?? [];
                for (var row = 0; row < rows.Count; row++)
                {
                    if (rows[row]?.Name == BadName)
                    {
                        issues.Add(
                            new ValidationIssue
                            {
                                Severity = ValidationIssueSeverity.Error,
                                Code = "bad-name",
                                ComponentId = "subComponentInput",
                                RowIndexes = [row],
                                DataElementId = WithoutDataElementId ? null : dataElement.Id,
                                CustomTextKey = TextKey,
                            }
                        );
                    }
                }
            }

            return issues;
        }
    }
}
