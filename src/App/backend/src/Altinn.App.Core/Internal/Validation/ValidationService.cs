using Altinn.App.Core.Features;
using Altinn.App.Core.Internal.Data;
using Altinn.App.Core.Models;
using Altinn.App.Core.Models.Expressions;
using Altinn.App.Core.Models.Layout;
using Altinn.App.Core.Models.Layout.Components;
using Altinn.App.Core.Models.Validation;
using Altinn.Platform.Storage.Interface.Models;
using Microsoft.Extensions.Logging;

namespace Altinn.App.Core.Internal.Validation;

/// <summary>
/// Main validation service that encapsulates all validation logic
/// </summary>
internal sealed class ValidationService : IValidationService
{
    private readonly IValidatorFactory _validatorFactory;
    private readonly ILogger<ValidationService> _logger;
    private readonly Telemetry? _telemetry;

    /// <summary>
    /// Constructor with DI services
    /// </summary>
    public ValidationService(
        IValidatorFactory validatorFactory,
        ILogger<ValidationService> logger,
        Telemetry? telemetry = null
    )
    {
        _validatorFactory = validatorFactory;
        _logger = logger;
        _telemetry = telemetry;
    }

    /// <inheritdoc/>
    public async Task<List<ValidationIssueWithSource>> ValidateInstanceAtTask(
        IInstanceDataAccessor dataAccessor,
        string taskId,
        List<string>? ignoredValidators,
        bool? onlyIncrementalValidators
    )
    {
        ArgumentNullException.ThrowIfNull(dataAccessor);
        ArgumentNullException.ThrowIfNull(dataAccessor.Instance);
        ArgumentNullException.ThrowIfNull(taskId);
        var language = dataAccessor.Language;

        using var activity = _telemetry?.StartValidateInstanceAtTaskActivity(taskId);
        using var timer = RequestSpanSummary.Current?.TimeValidation();

        var validators = _validatorFactory.GetValidators(taskId);
        // Filter out validators that should be ignored or not run incrementally
        if (onlyIncrementalValidators == true)
        {
            validators = validators.Where(v => !v.NoIncrementalValidation);
        }
        else if (onlyIncrementalValidators == false)
        {
            validators = validators.Where(v => v.NoIncrementalValidation);
        }

        // Remove ignored validators
        if (ignoredValidators is not null)
            validators = validators.Where(v =>
                !ignoredValidators.Contains(v.ValidationSource, StringComparer.OrdinalIgnoreCase)
            );

        validators = validators.ToArray();
        // Initialize the clean accessor if any validator requires it
        // or skip initialization if all validators can run with the complete data
        ICleanInstanceDataAccessor? cleanAccessor = validators.Any(c => c.ShouldRunAfterRemovingHiddenData)
            ? dataAccessor.GetCleanAccessor()
            : null;

        // Start the validation tasks (but don't await yet, so that they can run in parallel)
        var validationTasks = validators.Select(async v =>
        {
            using var validatorActivity = _telemetry?.StartRunValidatorActivity(v);
            try
            {
                IInstanceDataAccessor accessor =
                    v.ShouldRunAfterRemovingHiddenData && cleanAccessor is not null ? cleanAccessor : dataAccessor;
                var issues = await v.Validate(accessor, taskId, language);
                EnsureIssuesReferenceDataElements(issues, accessor.Instance, v);
                validatorActivity?.SetTag(Telemetry.InternalLabels.ValidatorIssueCount, issues.Count);
                // Change copies of the issues, so that the issues the validator returned stay as it made them
                var issuesWithSource = issues
                    .Select(issue =>
                        ValidationIssueWithSource.FromIssue(issue, v.ValidationSource, v.NoIncrementalValidation)
                    )
                    .ToList();
                await MapIssuesToOriginalRows(issuesWithSource, accessor, v);
                await TranslateIssues(issuesWithSource, dataAccessor);
                return KeyValuePair.Create(v.ValidationSource, issuesWithSource);
            }
            catch (Exception e) when (e is not InstanceStateConflictException)
            {
                _logger.LogError(
                    e,
                    "Error while running validator {ValidatorName} for task {TaskId} on instance {InstanceId}",
                    v.ValidationSource,
                    taskId,
                    dataAccessor.Instance.Id
                );
                validatorActivity?.Errored(e);
                throw;
            }
        });

        // Wait for all validation tasks to complete
        var lists = await Task.WhenAll(validationTasks);

        // Flatten the list of lists to a single list of issues
        var issues = lists.SelectMany(x => x.Value).ToList();
        activity?.SetTag(Telemetry.InternalLabels.ValidationTotalIssueCount, issues.Count);
        RequestSpanSummary.Current?.RecordValidation(issues.Count);
        return issues;
    }

    /// <inheritdoc/>
    public async Task<List<ValidationSourcePair>> ValidateIncrementalFormData(
        IInstanceDataAccessor dataAccessor,
        string taskId,
        DataElementChanges changes,
        List<string>? ignoredValidators
    )
    {
        ArgumentNullException.ThrowIfNull(dataAccessor);
        ArgumentNullException.ThrowIfNull(dataAccessor.Instance);
        ArgumentNullException.ThrowIfNull(taskId);
        ArgumentNullException.ThrowIfNull(changes);
        var language = dataAccessor.Language;

        using var activity = _telemetry?.StartValidateIncrementalActivity(taskId, changes);
        using var timer = RequestSpanSummary.Current?.TimeValidation();

        var validators = _validatorFactory
            .GetValidators(taskId)
            .Where(v =>
                !v.NoIncrementalValidation
                && !(ignoredValidators?.Contains(v.ValidationSource, StringComparer.OrdinalIgnoreCase) ?? false)
            )
            .ToArray();

        DataElementChanges cleanChanges = changes;
        ICleanInstanceDataAccessor? cleanAccessor = null;
        var rowMappingChanged = false;
        if (validators.Any(p => p.ShouldRunAfterRemovingHiddenData))
        {
            // Run validations on clean
            cleanAccessor = dataAccessor.GetCleanAccessor();
            var previousCleanAccessor = dataAccessor.GetPreviousDataAccessor().GetCleanAccessor();

            cleanChanges = await CleanFormDataChanges(changes, previousCleanAccessor, cleanAccessor);
            // Issues from clean validators were mapped to the original rows past the rows deleted before this change.
            // When other rows move now, the mapping differs, so every clean validator must run again. An
            // expression in one data element can hide rows in another, so compare the rows of the whole task.
            var movingRows = await GetRowsBeforeKeptRows(cleanAccessor);
            rowMappingChanged = !movingRows.SetEquals(await GetRowsBeforeKeptRows(previousCleanAccessor));
        }

        // Start the validation tasks (but don't await yet, so that they can run in parallel)
        var validationTasks = validators.Select(async validator =>
        {
            using var validatorActivity = _telemetry?.StartRunValidatorActivity(validator);
            try
            {
                var runsOnCleanData = validator.ShouldRunAfterRemovingHiddenData;
                IInstanceDataAccessor localAccessor =
                    runsOnCleanData && cleanAccessor is not null ? cleanAccessor : dataAccessor;
                var localChanges = runsOnCleanData ? cleanChanges : changes;
                // A clean validator's earlier issues are on other rows when the row mapping changed
                var hasRelevantChanges =
                    (runsOnCleanData && rowMappingChanged)
                    || await validator.HasRelevantChanges(localAccessor, taskId, localChanges);
                validatorActivity?.SetTag(Telemetry.InternalLabels.ValidatorHasRelevantChanges, hasRelevantChanges);
                if (hasRelevantChanges)
                {
                    var issues = await validator.Validate(localAccessor, taskId, language);
                    EnsureIssuesReferenceDataElements(issues, localAccessor.Instance, validator);
                    validatorActivity?.SetTag(Telemetry.InternalLabels.ValidatorIssueCount, issues.Count);
                    // Change copies of the issues, so that the issues the validator returned stay as it made them
                    var issuesWithSource = issues
                        .Select(i =>
                            ValidationIssueWithSource.FromIssue(
                                i,
                                validator.ValidationSource,
                                validator.NoIncrementalValidation
                            )
                        )
                        .ToList();
                    await MapIssuesToOriginalRows(issuesWithSource, localAccessor, validator);
                    await TranslateIssues(issuesWithSource, dataAccessor);
                    return new ValidationSourcePair(validator.ValidationSource, issuesWithSource);
                }

                return null;
            }
            catch (Exception e) when (e is not InstanceStateConflictException)
            {
                _logger.LogError(
                    e,
                    "Error while running validator {validatorName} on task {taskId} in instance {instanceId}",
                    validator.GetType().Name,
                    taskId,
                    dataAccessor.Instance.Id
                );
                validatorActivity?.Errored(e);
                throw;
            }
        });

        // Wait for all validation tasks to complete

        var lists = await Task.WhenAll(validationTasks);

        var errorCount = lists.Sum(k => k?.Issues.Count ?? 0);
        activity?.SetTag(Telemetry.InternalLabels.ValidationTotalIssueCount, errorCount);
        RequestSpanSummary.Current?.RecordValidation(errorCount);
        return lists.OfType<ValidationSourcePair>().ToList();
    }

    /// <summary>
    /// Change the <see cref="ValidationIssueWithSource.Field"/> and <see cref="ValidationIssueWithSource.RowIndexes"/>
    /// of issues found in the cleaned data to the same field and rows in the original data, where hidden rows are not
    /// deleted.
    /// </summary>
    /// <remarks>
    /// <see cref="ValidationIssueWithSource.ComponentId"/> is in the layout of the subform the data element of the
    /// issue belongs to, or else in the layout of the task. <see cref="ValidationIssueWithSource.RowIndexes"/> count
    /// the rows of the repeating groups it is in, in the data element their bindings point to. An issue whose
    /// component isn't in that layout, whose row indexes don't match the groups, or whose rows can't be mapped loses
    /// its component and row indexes, so that it is shown by its field, if it has one, and the problem is logged as an
    /// error in the validator.
    /// </remarks>
    private async Task MapIssuesToOriginalRows(
        List<ValidationIssueWithSource> issues,
        IInstanceDataAccessor accessor,
        IValidator validator
    )
    {
        if (accessor is not ICleanInstanceDataAccessor cleanAccessor)
        {
            return;
        }

        if (!issues.Exists(i => i.Field is not null || i.ComponentId is not null))
        {
            return;
        }

        // Rows deleted at the end of a list, such as every row of a hidden group, move no other row
        var rowsDeleted = (await GetRowsBeforeKeptRows(cleanAccessor)).Count > 0;
        foreach (var issue in issues)
        {
            // EnsureIssuesReferenceDataElements makes sure an issue with a field has a data element
            if (rowsDeleted && issue is { Field: not null, DataElementId: not null })
            {
                issue.Field = await cleanAccessor.ToOriginalField(
                    new DataElementIdentifier(issue.DataElementId),
                    issue.Field
                );
            }

            if (issue.ComponentId is not { } componentId || cleanAccessor.Layout is not { } layouts)
            {
                continue;
            }

            if (await MapRowIndexes(cleanAccessor, layouts, issue, componentId, rowsDeleted) is { } problem)
            {
                _logger.LogError(
                    "Validator {ValidationSource} returned an issue with code {Code} on instance {InstanceId} where "
                        + "{Problem}. Its ComponentId and RowIndexes were removed.",
                    validator.ValidationSource,
                    issue.Code,
                    cleanAccessor.Instance.Id,
                    problem
                );
                issue.ComponentId = null;
                issue.RowIndexes = null;
            }
        }
    }

    /// <summary>
    /// Fill in the description of issues that only have a text key, after their fields and rows are mapped to the
    /// original data, so that the text's variables are read from the data and the row the user sees.
    /// </summary>
    /// <remarks>
    /// The text is in the <see cref="IInstanceDataAccessor.Language"/> of the accessor, and the variables in a repeating
    /// group are read in the row of the issue's component.
    /// </remarks>
    private static async Task TranslateIssues(
        List<ValidationIssueWithSource> issues,
        IInstanceDataAccessor originalAccessor
    )
    {
        var untranslated = issues
            .Where(issue => string.IsNullOrEmpty(issue.Description) && !string.IsNullOrEmpty(issue.CustomTextKey))
            .ToList();
        if (untranslated.Count == 0)
        {
            return;
        }

        foreach (var issue in untranslated)
        {
            if (issue.CustomTextKey is not { } key)
            {
                continue;
            }

            issue.Description =
                await originalAccessor.TranslateTextKey(
                    key,
                    ContextOfIssue(originalAccessor, issue),
                    issue.CustomTextParameters
                ) ?? issue.Description;
        }
    }

    /// <summary>
    /// The component and row of the issue, or only its data element, to read the variables of its text in
    /// </summary>
    private static ComponentContext? ContextOfIssue(IInstanceDataAccessor accessor, ValidationIssueWithSource issue)
    {
        DataElementIdentifier? dataElement = null;
        if (issue.DataElementId is not null)
        {
            dataElement = new DataElementIdentifier(issue.DataElementId);
        }

        // Without row indexes, the rows of the issue's field, such as [1, 2] for group[1].nested[2].name
        var fieldRowIndexes = issue.Field is null ? null : RemovedRowsIndexMap.Indexes(issue.Field);
        var rowIndexes = issue.RowIndexes?.ToArray() ?? (fieldRowIndexes is { Length: > 0 } ? fieldRowIndexes : null);

        if (issue.ComponentId is { } componentId && accessor.Layout is { } layouts)
        {
            var (folder, defaultDataElement) = FolderOfIssue(accessor, layouts, issue);
            if (folder.ComponentsById.TryGetValue(componentId, out var component))
            {
                return new ComponentContext(accessor, component, rowIndexes, defaultDataElement);
            }
        }

        return dataElement is null ? null : new ComponentContext(accessor, null, rowIndexes, dataElement);
    }

    /// <summary>
    /// Check that the component of the issue is in the layout with as many row indexes as repeating groups around it,
    /// and map the row indexes past the deleted rows, through the path to the row of the innermost group.
    /// </summary>
    /// <returns>What is wrong with the component or row indexes, or null when they are right</returns>
    private static async Task<string?> MapRowIndexes(
        ICleanInstanceDataAccessor cleanAccessor,
        LayoutModel layouts,
        ValidationIssueWithSource issue,
        string componentId,
        bool rowsDeleted
    )
    {
        var (folder, defaultDataElement) = FolderOfIssue(cleanAccessor, layouts, issue);
        if (!folder.RepeatingGroupBindings.TryGetValue(componentId, out var groupBindings))
        {
            return $"component '{componentId}' is not in the layout of {folder.Name}";
        }

        var rowIndexes = issue.RowIndexes ?? [];
        if (groupBindings.Length != rowIndexes.Count)
        {
            return $"component '{componentId}' is in {groupBindings.Length} repeating groups, but the issue has "
                + $"{rowIndexes.Count} row indexes";
        }

        if (!rowsDeleted || rowIndexes.Count == 0)
        {
            return null;
        }

        // The rows are in the data element the binding of the innermost group points to
        var innermostGroup = groupBindings[^1];
        if (innermostGroup.DataType is null && defaultDataElement is null)
        {
            return $"component '{componentId}' is in subform {folder.Name}, but the issue has no DataElementId, and the "
                + "instance does not have exactly one data element of the subform";
        }

        var formData = await cleanAccessor.GetFormDataWrapper(innermostGroup, defaultDataElement);
        // group.nested with [0, 1] gives group[0].nested[1]
        var cleanRowPath = formData?.AddIndexToPath(innermostGroup.Field, rowIndexes.ToArray());
        if (formData?.DataElement is not { } dataElement || cleanRowPath is null)
        {
            return $"the rows of component '{componentId}' are not in the data";
        }

        var originalRowIndexes = RemovedRowsIndexMap.Indexes(
            await cleanAccessor.ToOriginalField(dataElement, cleanRowPath)
        );
        if (originalRowIndexes.Length != rowIndexes.Count)
        {
            return $"row indexes [{string.Join(", ", rowIndexes)}] of component '{componentId}' could not be mapped "
                + "past the hidden rows";
        }

        issue.RowIndexes = originalRowIndexes;
        return null;
    }

    /// <summary>
    /// The folder with the layout the component of the issue is in, and the data element its bindings without a data
    /// type point to: the layout of a subform of the task, when the issue's data element belongs to one, or else the
    /// layout of the task.
    /// </summary>
    /// <remarks>
    /// Only the folders the task's layout uses as subforms are searched, since another task's folder can have the
    /// same data type as the task. An issue without a data element, on a component that is only in a subform, is in
    /// that subform, and in its data element when the instance has only one.
    /// </remarks>
    private static (UiFolderComponent Folder, DataElementIdentifier? DefaultDataElement) FolderOfIssue(
        IInstanceDataAccessor accessor,
        LayoutModel layouts,
        ValidationIssueWithSource issue
    )
    {
        var taskFolder = layouts.DefaultFolder;
        var subformFolderNames = taskFolder
            .ComponentsById.Values.OfType<SubFormComponent>()
            .Select(subform => subform.LayoutSetId)
            .ToHashSet(StringComparer.Ordinal);
        var subformFolders = layouts.Folders.Where(folder => subformFolderNames.Contains(folder.Name));
        if (issue.DataElementId is not null)
        {
            var dataElement = new DataElementIdentifier(issue.DataElementId);
            var dataType = accessor.GetDataElement(dataElement).DataType;
            if (dataType != taskFolder.DefaultDataType.Id)
            {
                var subform = subformFolders.FirstOrDefault(folder => folder.DefaultDataType.Id == dataType);
                if (subform is not null)
                {
                    return (subform, dataElement);
                }
            }
        }
        else if (issue.ComponentId is { } componentId && !taskFolder.ComponentsById.ContainsKey(componentId))
        {
            // A subform component without a data element: its data element is known when the subform has only one
            var subform = subformFolders.FirstOrDefault(folder => folder.ComponentsById.ContainsKey(componentId));
            if (subform is not null)
            {
                var subformDataElements = accessor
                    .Instance.Data.Where(dataElement => dataElement.DataType == subform.DefaultDataType.Id)
                    .Take(2)
                    .ToList();
                return (
                    subform,
                    subformDataElements.Count == 1
                        ? new DataElementIdentifier(subformDataElements[0])
                        : (DataElementIdentifier?)null
                );
            }
        }

        return (taskFolder, layouts.GetDefaultDataElementId(accessor.Instance));
    }

    /// <summary>
    /// The deleted rows that move a kept row after them, and so change where issues found in the cleaned data are
    /// </summary>
    private static Task<IReadOnlySet<DataReference>> GetRowsBeforeKeptRows(ICleanInstanceDataAccessor cleanAccessor) =>
        cleanAccessor is CleanInstanceDataAccessor clean
            ? clean.GetRowsBeforeKeptRows()
            : cleanAccessor.GetDeletedRows();

    /// <summary>
    /// Throws when an issue has a field without the data element the field is in, row indexes without a component, or
    /// a data element the instance does not have. The frontend can only show an issue on its field when it knows the
    /// data element, and row indexes are the rows of the component. A component without a data element is in the
    /// layout of the task.
    /// </summary>
    private static void EnsureIssuesReferenceDataElements(
        List<ValidationIssue> issues,
        Instance instance,
        IValidator validator
    )
    {
        foreach (var issue in issues)
        {
            if (issue is { RowIndexes: not null, ComponentId: null })
            {
                throw new InvalidOperationException(
                    $"Validator {validator.ValidationSource} returned an issue with RowIndexes and code "
                        + $"'{issue.Code}' but no ComponentId. RowIndexes are the rows of the component, so set "
                        + "ComponentId, or remove RowIndexes."
                );
            }

            if (issue.DataElementId is null)
            {
                if (issue.Field is not null)
                {
                    throw new InvalidOperationException(
                        $"Validator {validator.ValidationSource} returned an issue with Field '{issue.Field}' and "
                            + $"code '{issue.Code}' but no DataElementId. Set DataElementId to the id of the data "
                            + "element the field is in."
                    );
                }
            }
            else if (instance.Data?.Exists(dataElement => dataElement.Id == issue.DataElementId) is not true)
            {
                throw new InvalidOperationException(
                    $"Validator {validator.ValidationSource} returned an issue with code '{issue.Code}' for data "
                        + $"element {issue.DataElementId}, which instance {instance.Id} does not have."
                );
            }
        }
    }

    private static async Task<DataElementChanges> CleanFormDataChanges(
        DataElementChanges changes,
        IInstanceDataAccessor previousAccessor,
        IInstanceDataAccessor cleanAccessor
    )
    {
        var cleanedChangeList = new List<DataElementChange>();

        foreach (var change in changes.AllChanges)
        {
            // Clean FormDataChange updates but keep other changes as is. A deleted element is no longer
            // available to the accessors, so there is nothing to clean.
            if (change is FormDataChange { DataElement: not null, Type: not ChangeType.Deleted } fdc)
            {
                cleanedChangeList.Add(
                    new FormDataChange(
                        contentType: fdc.ContentType,
                        dataElement: fdc.DataElement,
                        dataType: fdc.DataType,
                        type: fdc.Type,
                        previousFormDataWrapper: await previousAccessor.GetFormDataWrapper(fdc.DataElementIdentifier),
                        currentFormDataWrapper: await cleanAccessor.GetFormDataWrapper(fdc.DataElementIdentifier),
                        // The binary data is kept as is, because logic is assumed to not use it
                        currentBinaryData: fdc.CurrentBinaryData,
                        previousBinaryData: fdc.PreviousBinaryData
                    )
                );
            }
            else
            {
                cleanedChangeList.Add(change);
            }
        }

        return new DataElementChanges(cleanedChangeList);
    }
}
