using System;
using System.Collections.Generic;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>Why the process and metadata could not establish a valid default data type for the UI.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
enum V9UiBindingIssue
{
    /// <summary>The task needs a binding or there is no declaration to check.</summary>
    MissingDataType,

    /// <summary>The type is unknown, so only the app can establish whether a binding is optional.</summary>
    UnknownTaskType,

    /// <summary>The process is malformed or ambiguous.</summary>
    ProcessUnavailable,

    /// <summary>The data type declarations are missing, malformed or ambiguous.</summary>
    MetadataUnavailable,

    /// <summary>The data type is absent from the metadata.</summary>
    UndeclaredDataType,
}

/// <summary>The evidence available when connecting a task's UI to a model in an app.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class V9UiBindings
{
    private readonly DataTypeDeclarations? _dataTypes;
    private readonly Dictionary<string, string?>? _tasks;

    private V9UiBindings(
        AppFilePath? metadata,
        DataTypeDeclarations? dataTypes,
        AppFilePath? process,
        Dictionary<string, string?>? tasks
    )
    {
        Metadata = metadata;
        _dataTypes = dataTypes;
        Process = process;
        _tasks = tasks;
    }

    /// <summary>
    /// Builds a binding view from the observed application metadata and process definition.
    /// Pass a non-null path with a null document when a file existed but could not be read unambiguously.
    /// </summary>
    public static V9UiBindings From(
        AppFilePath? metadataPath,
        FormsApplicationMetadata? metadata,
        AppFilePath? processPath,
        FormsProcess? process
    )
    {
        if (metadataPath is null && metadata is not null)
        {
            throw new ArgumentException("A metadata document requires its observed path.", nameof(metadataPath));
        }

        if (processPath is null && process is not null)
        {
            throw new ArgumentException("A process document requires its observed path.", nameof(processPath));
        }

        return new V9UiBindings(
            metadataPath,
            metadata is not null ? new DataTypeDeclarations(metadata) : null,
            processPath,
            ReadTasks(process)
        );
    }

    private static Dictionary<string, string?>? ReadTasks(FormsProcess? process)
    {
        if (process is null || !process.HasSingleProcess)
        {
            return null;
        }

        var tasks = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var task in process.Tasks)
        {
            if (task.Id is not { Length: > 0 } id || tasks.ContainsKey(id) || task.HasAmbiguousType)
            {
                return null;
            }

            tasks.Add(id, task.Type);
        }

        return tasks;
    }

    /// <summary>The observed application metadata, including when it could not be read.</summary>
    public AppFilePath? Metadata { get; }

    /// <summary>The observed process definition, including when it could not be read.</summary>
    public AppFilePath? Process { get; }

    /// <summary>Returns the type exactly as declared, or <c>null</c> when no declaration is available.</summary>
    public string? TaskType(string taskId) =>
        _tasks is not null && _tasks.TryGetValue(taskId, out var type) ? type : null;

    /// <summary>
    /// Checks a v9 UI binding against the available declarations. A null task represents an optional
    /// standalone UI folder such as a custom receipt; use <see cref="CheckSubformDefaultDataType"/>
    /// for subforms, which always require a default data type. Only a known task type can establish
    /// that a task binding is optional.
    /// </summary>
    public V9UiBindingIssue? CheckDefaultDataType(string? taskId, string? dataType) =>
        CheckDefaultDataType(taskId, dataType, requireDataType: false);

    /// <summary>
    /// Checks a v9 subform UI binding against the available declarations. Subforms always require a
    /// declared default data type.
    /// </summary>
    public V9UiBindingIssue? CheckSubformDefaultDataType(string? dataType) =>
        CheckDefaultDataType(taskId: null, dataType, requireDataType: true);

    private V9UiBindingIssue? CheckDefaultDataType(string? taskId, string? dataType, bool requireDataType)
    {
        if (taskId is not null && Process is not null && _tasks is null)
        {
            return V9UiBindingIssue.ProcessUnavailable;
        }

        var type = taskId is null ? null : TaskType(taskId);
        bool? required = type is null ? null : V9BuiltInTaskTypes.RequiresDefaultDataType(type);
        if (dataType is null || string.IsNullOrWhiteSpace(dataType))
        {
            if (!requireDataType && (taskId is null || required is false))
            {
                return null;
            }

            return type is not null && required is null
                ? V9UiBindingIssue.UnknownTaskType
                : V9UiBindingIssue.MissingDataType;
        }

        // Standalone UI files can be checked without an app. A malformed metadata file or a task that
        // needs a binding must never be mistaken for this case.
        if (_dataTypes is null)
        {
            return Metadata is not null || (type is not null && required is not false)
                ? V9UiBindingIssue.MetadataUnavailable
                : null;
        }

        if (!_dataTypes.IsComplete)
        {
            return V9UiBindingIssue.MetadataUnavailable;
        }

        return _dataTypes.Contains(dataType) ? null : V9UiBindingIssue.UndeclaredDataType;
    }
}
