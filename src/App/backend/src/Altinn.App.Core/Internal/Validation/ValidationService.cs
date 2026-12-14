using Altinn.App.Core.Features;
using Altinn.App.Core.Internal.Data;
using Altinn.App.Core.Internal.Texts;
using Altinn.App.Core.Models;
using Altinn.App.Core.Models.Layout;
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
    private readonly ITranslationService _translationService;
    private readonly ILogger<ValidationService> _logger;
    private readonly Telemetry? _telemetry;

    /// <summary>
    /// Constructor with DI services
    /// </summary>
    public ValidationService(
        IValidatorFactory validatorFactory,
        ITranslationService translationService,
        ILogger<ValidationService> logger,
        Telemetry? telemetry = null
    )
    {
        _validatorFactory = validatorFactory;
        _translationService = translationService;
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
                await MapIssuesToOriginalRows(issuesWithSource, accessor);
                await _translationService.TranslateValidationIssues(issuesWithSource, language);
                return KeyValuePair.Create(v.ValidationSource, issuesWithSource);
            }
            catch (Exception e)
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
                    await MapIssuesToOriginalRows(issuesWithSource, localAccessor);
                    await _translationService.TranslateValidationIssues(issuesWithSource, language);
                    return new ValidationSourcePair(validator.ValidationSource, issuesWithSource);
                }

                return null;
            }
            catch (Exception e)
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
        return lists.OfType<ValidationSourcePair>().ToList();
    }

    /// <summary>
    /// The cleaned data has no rows for hidden repeating group rows, so an index in the field of an issue found in the
    /// cleaned data can point to another row in the data the user sees. Map it back to the same row.
    /// </summary>
    /// <remarks>
    /// <see cref="ValidationIssueWithSource.RowIndexes"/> count the rows of the repeating groups the component is in,
    /// which can be in any data element of the task, and can't be mapped here. They are removed when any row was
    /// deleted, and an issue with a field then loses its component too, so that it is shown by its field.
    /// </remarks>
    private static async Task MapIssuesToOriginalRows(
        List<ValidationIssueWithSource> issues,
        IInstanceDataAccessor accessor
    )
    {
        if (accessor is not ICleanInstanceDataAccessor cleanAccessor)
        {
            return;
        }

        if (!issues.Exists(i => i.Field is not null || i.RowIndexes is not null))
        {
            return;
        }

        // Rows deleted at the end of a list, such as every row of a hidden group, move no other row
        if ((await GetRowsBeforeKeptRows(cleanAccessor)).Count == 0)
        {
            return;
        }

        foreach (var issue in issues)
        {
            // EnsureIssuesReferenceDataElements makes sure an issue with a field has a data element
            if (issue is { Field: not null, DataElementId: not null })
            {
                issue.Field = await cleanAccessor.ToOriginalField(
                    new DataElementIdentifier(issue.DataElementId),
                    issue.Field
                );
            }

            if (issue.RowIndexes is { Count: > 0 })
            {
                // Rows may have moved, so the indexes can be wrong. Without them, the frontend shows an issue with a
                // component on no row, so let it show the issue by its field instead.
                issue.RowIndexes = null;
                if (issue.Field is not null)
                {
                    issue.ComponentId = null;
                }
            }
        }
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
