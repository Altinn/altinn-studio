using Altinn.App.Core.Features;
using Altinn.App.Core.Internal.Data;
using Altinn.App.Core.Internal.Texts;
using Altinn.App.Core.Models;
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
        bool? onlyIncrementalValidators,
        string? language
    )
    {
        ArgumentNullException.ThrowIfNull(dataAccessor);
        ArgumentNullException.ThrowIfNull(dataAccessor.Instance);
        ArgumentNullException.ThrowIfNull(taskId);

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

        var cleanAccessor = dataAccessor;
        validators = validators.ToArray();
        // Initialize the clean accessor if any validator requires it
        // or skip initialization if all validators can run with the complete data
        if (validators.Any(c => c.ShouldRunAfterRemovingHiddenData))
        {
            cleanAccessor = dataAccessor.GetCleanAccessor();
        }

        // Start the validation tasks (but don't await yet, so that they can run in parallel)
        var validationTasks = validators.Select(async v =>
        {
            using var validatorActivity = _telemetry?.StartRunValidatorActivity(v);
            try
            {
                var accessor = v.ShouldRunAfterRemovingHiddenData ? cleanAccessor : dataAccessor;
                var issues = await v.Validate(accessor, taskId, language);
                EnsureIssuesReferenceDataElements(issues, accessor.Instance, v);
                validatorActivity?.SetTag(Telemetry.InternalLabels.ValidatorIssueCount, issues.Count);
                // Change copies of the issues, so that the issues the validator returned stay as it made them
                var issuesWithSource = issues
                    .Select(issue =>
                        ValidationIssueWithSource.FromIssue(issue, v.ValidationSource, v.NoIncrementalValidation)
                    )
                    .ToList();
                await MapIssuesToOriginalRows(issuesWithSource, accessor, v, dataAccessor.Instance);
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
        List<string>? ignoredValidators,
        string? language
    )
    {
        ArgumentNullException.ThrowIfNull(dataAccessor.Instance);
        ArgumentNullException.ThrowIfNull(taskId);
        ArgumentNullException.ThrowIfNull(changes);

        using var activity = _telemetry?.StartValidateIncrementalActivity(taskId, changes);

        var validators = _validatorFactory
            .GetValidators(taskId)
            .Where(v =>
                !v.NoIncrementalValidation
                && !(ignoredValidators?.Contains(v.ValidationSource, StringComparer.OrdinalIgnoreCase) ?? false)
            )
            .ToArray();

        DataElementChanges cleanChanges = changes;
        IInstanceDataAccessor cleanAccessor = dataAccessor;
        var deletedRowsChanged = false;
        if (validators.Any(p => p.ShouldRunAfterRemovingHiddenData))
        {
            // Run validations on clean
            var currentCleanAccessor = dataAccessor.GetCleanAccessor();
            var previousCleanAccessor = dataAccessor.GetPreviousDataAccessor().GetCleanAccessor();
            cleanAccessor = currentCleanAccessor;

            cleanChanges = await CleanFormDataChanges(changes, previousCleanAccessor, currentCleanAccessor);
            // An expression in one data element can hide rows in another, so compare the rows of the whole task
            var deletedRows = await currentCleanAccessor.GetDeletedRows();
            deletedRowsChanged = !deletedRows.SetEquals(await previousCleanAccessor.GetDeletedRows());
        }

        // Start the validation tasks (but don't await yet, so that they can run in parallel)
        var validationTasks = validators.Select(async validator =>
        {
            using var validatorActivity = _telemetry?.StartRunValidatorActivity(validator);
            try
            {
                var runsOnCleanData = validator.ShouldRunAfterRemovingHiddenData;
                var localAccessor = runsOnCleanData ? cleanAccessor : dataAccessor;
                var localChanges = runsOnCleanData ? cleanChanges : changes;
                // The issues a validator found in the cleaned data were mapped past the rows deleted then. When other
                // rows are deleted now, the same issues belong to other rows, so the validator must run again.
                var hasRelevantChanges =
                    (runsOnCleanData && deletedRowsChanged)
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
                    await MapIssuesToOriginalRows(issuesWithSource, localAccessor, validator, dataAccessor.Instance);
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
    /// An issue whose component isn't in the layout, or whose row indexes don't match it, loses both, and the problem
    /// is logged as an error in the validator.
    /// </remarks>
    private async Task MapIssuesToOriginalRows(
        List<ValidationIssueWithSource> issues,
        IInstanceDataAccessor accessor,
        IValidator validator,
        Instance instance
    )
    {
        if (accessor is not CleanInstanceDataAccessor cleanAccessor)
        {
            return;
        }

        foreach (var (issue, problem) in await cleanAccessor.MapIssuesToOriginalRows(issues))
        {
            _logger.LogError(
                "Validator {ValidationSource} returned an issue with code {Code} on instance {InstanceId} where {Problem}. "
                    + "Its ComponentId and RowIndexes were removed.",
                validator.ValidationSource,
                issue.Code,
                instance.Id,
                problem
            );
        }
    }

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
