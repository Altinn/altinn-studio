using System.Collections.Frozen;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.AppEditing;

/// <summary>The evidence available when connecting a task's UI to a model in an app.</summary>
public sealed class TaskBindings
{
    private readonly FrozenSet<string>? _dataTypes;
    private readonly FrozenDictionary<string, string>? _tasks;

    internal TaskBindings(
        AppFilePath? metadata,
        FrozenSet<string>? dataTypes,
        AppFilePath? process,
        FrozenDictionary<string, string>? tasks
    )
    {
        Metadata = metadata;
        _dataTypes = dataTypes;
        Process = process;
        _tasks = tasks;
    }

    /// <summary>The observed application metadata, including when it could not be read.</summary>
    public AppFilePath? Metadata { get; }

    /// <summary>The observed process definition, including when it could not be read.</summary>
    public AppFilePath? Process { get; }

    /// <summary>
    /// Checks a requested binding without editing a document. Pass a null task for a standalone
    /// UI folder such as a subform. An unknown task cannot establish that a model is optional.
    /// </summary>
    public TaskSettingsIssue? CheckDefaultDataType(string? taskId, string? dataType)
    {
        if (taskId is not null && Process is not null && _tasks is null)
            return TaskSettingsIssue.ProcessUnavailable;

        string? taskType = null;
        if (taskId is not null)
            _tasks?.TryGetValue(taskId, out taskType);
        bool required = taskType is "DATA" or "PAYMENT" or "SIGNING";
        if (string.IsNullOrWhiteSpace(dataType))
            return required || (taskId is not null && string.IsNullOrEmpty(taskType))
                ? TaskSettingsIssue.MissingDataType
                : null;

        // A standalone set of UI files can be edited without an app. A malformed metadata file
        // or a task that requires a binding must never be mistaken for this case.
        if (_dataTypes is null)
            return required || Metadata is not null ? TaskSettingsIssue.MetadataUnavailable : null;
        return _dataTypes.Contains(dataType) ? null : TaskSettingsIssue.UndeclaredDataType;
    }
}
