using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using StorageModels = Altinn.Platform.Storage.Interface.Models;

namespace Altinn.App.Core.Models.Immutable;

/// <summary>
/// An immutable copy of <see cref="StorageModels.DataType"/>, part of <see cref="ApplicationMetadata"/>.
/// </summary>
internal sealed class DataType
{
    private readonly bool _descriptionMissing;
    private readonly bool _allowedContentTypesMissing;
    private readonly bool _allowedContributersMissing;
    private readonly bool _allowedContributorsMissing;
    private readonly bool _taskIdsMissing;
    private readonly bool _enabledFileAnalysersMissing;
    private readonly bool _enabledFileValidatorsMissing;
    private readonly bool _allowedKeysForUserDefinedMetadataMissing;

    private DataType(StorageModels.DataType legacy)
    {
        Id = legacy.Id;
        Description = MetadataCopy.ToImmutable(legacy.Description, out _descriptionMissing);
        AllowedContentTypes = MetadataCopy.ToImmutable(legacy.AllowedContentTypes, out _allowedContentTypesMissing);
#pragma warning disable CS0618 // Copied until Storage removes it
        AllowedContributers = MetadataCopy.ToImmutable(legacy.AllowedContributers, out _allowedContributersMissing);
        TaskId = legacy.TaskId;
        EnablePdfCreation = legacy.EnablePdfCreation;
#pragma warning restore CS0618
        AllowedContributors = MetadataCopy.ToImmutable(legacy.AllowedContributors, out _allowedContributorsMissing);
        ActionRequiredToRead = legacy.ActionRequiredToRead;
        ActionRequiredToWrite = legacy.ActionRequiredToWrite;
        AppLogic = ApplicationLogic.From(legacy.AppLogic);
        TaskIds = MetadataCopy.ToImmutable(legacy.TaskIds, out _taskIdsMissing);
        MaxSize = legacy.MaxSize;
        MaxCount = legacy.MaxCount;
        MinCount = legacy.MinCount;
        Grouping = legacy.Grouping;
        EnableFileScan = legacy.EnableFileScan;
        ValidationErrorOnPendingFileScan = legacy.ValidationErrorOnPendingFileScan;
        EnabledFileAnalysers = MetadataCopy.ToImmutable(legacy.EnabledFileAnalysers, out _enabledFileAnalysersMissing);
        EnabledFileValidators = MetadataCopy.ToImmutable(
            legacy.EnabledFileValidators,
            out _enabledFileValidatorsMissing
        );
        AllowedKeysForUserDefinedMetadata = MetadataCopy.ToImmutable(
            legacy.AllowedKeysForUserDefinedMetadata,
            out _allowedKeysForUserDefinedMetadataMissing
        );
    }

    /// <inheritdoc cref="StorageModels.DataType.Id"/>
    public string? Id { get; }

    /// <inheritdoc cref="StorageModels.DataType.Description"/>
    /// <remarks>Empty when the file has none.</remarks>
    public ImmutableOrderedDictionary<string, string> Description { get; }

    /// <inheritdoc cref="StorageModels.DataType.AllowedContentTypes"/>
    /// <remarks>Empty when the file has none.</remarks>
    public ImmutableArray<string> AllowedContentTypes { get; }

    /// <inheritdoc cref="StorageModels.DataType.AllowedContributers"/>
    /// <remarks>Empty when the file has none.</remarks>
    [Obsolete("Use AllowedContributors instead. This property will be removed in a future version.")]
    public ImmutableArray<string> AllowedContributers { get; }

    /// <inheritdoc cref="StorageModels.DataType.AllowedContributors"/>
    /// <remarks>Empty when the file has none.</remarks>
    public ImmutableArray<string> AllowedContributors { get; }

    /// <inheritdoc cref="StorageModels.DataType.ActionRequiredToRead"/>
    public string? ActionRequiredToRead { get; }

    /// <inheritdoc cref="StorageModels.DataType.ActionRequiredToWrite"/>
    public string? ActionRequiredToWrite { get; }

    /// <inheritdoc cref="StorageModels.DataType.AppLogic"/>
    public ApplicationLogic? AppLogic { get; }

    /// <inheritdoc cref="StorageModels.DataType.TaskId"/>
    [Obsolete("Use TaskIds instead. v9 apps ignore TaskId; v8 apps read only TaskId.")]
    public string? TaskId { get; }

    /// <inheritdoc cref="StorageModels.DataType.TaskIds"/>
    /// <remarks>Empty when the file has none.</remarks>
    public ImmutableArray<string> TaskIds { get; }

    /// <inheritdoc cref="StorageModels.DataType.MaxSize"/>
    public int? MaxSize { get; }

    /// <inheritdoc cref="StorageModels.DataType.MaxCount"/>
    public int MaxCount { get; }

    /// <inheritdoc cref="StorageModels.DataType.MinCount"/>
    public int MinCount { get; }

    /// <inheritdoc cref="StorageModels.DataType.Grouping"/>
    public string? Grouping { get; }

    /// <inheritdoc cref="StorageModels.DataType.EnablePdfCreation"/>
    [Obsolete(
        "Deprecated: configure a PDF service task in the process instead, supported by app backends from v8.9 onwards. Ignored entirely by v9 app backends. Now nullable for backwards compatibility - absent no longer means true, so read it as (EnablePdfCreation ?? true)."
    )]
    public bool? EnablePdfCreation { get; }

    /// <inheritdoc cref="StorageModels.DataType.EnableFileScan"/>
    public bool EnableFileScan { get; }

    /// <inheritdoc cref="StorageModels.DataType.ValidationErrorOnPendingFileScan"/>
    public bool ValidationErrorOnPendingFileScan { get; }

    /// <inheritdoc cref="StorageModels.DataType.EnabledFileAnalysers"/>
    /// <remarks>Empty when the file has none.</remarks>
    public ImmutableArray<string> EnabledFileAnalysers { get; }

    /// <inheritdoc cref="StorageModels.DataType.EnabledFileValidators"/>
    /// <remarks>Empty when the file has none.</remarks>
    public ImmutableArray<string> EnabledFileValidators { get; }

    /// <inheritdoc cref="StorageModels.DataType.AllowedKeysForUserDefinedMetadata"/>
    /// <remarks>Empty when the file has none.</remarks>
    public ImmutableArray<string> AllowedKeysForUserDefinedMetadata { get; }

    /// <summary>
    /// Copies <paramref name="legacy"/>, which can be changed afterwards without changing the copy; null when it is null.
    /// </summary>
    [return: NotNullIfNotNull(nameof(legacy))]
    internal static DataType? From(StorageModels.DataType? legacy) => legacy is null ? null : new(legacy);

    /// <summary>
    /// A new mutable copy, equal to the one this was copied from.
    /// </summary>
    internal StorageModels.DataType ToLegacy() =>
        new()
        {
            Id = Id,
            Description = MetadataCopy.ToDictionary<StorageModels.LanguageString, string, string>(
                Description,
                _descriptionMissing
            ),
            AllowedContentTypes = MetadataCopy.ToList(AllowedContentTypes, _allowedContentTypesMissing),
#pragma warning disable CS0618 // Copied until Storage removes it
            AllowedContributers = MetadataCopy.ToList(AllowedContributers, _allowedContributersMissing),
            TaskId = TaskId,
            EnablePdfCreation = EnablePdfCreation,
#pragma warning restore CS0618
            AllowedContributors = MetadataCopy.ToList(AllowedContributors, _allowedContributorsMissing),
            ActionRequiredToRead = ActionRequiredToRead,
            ActionRequiredToWrite = ActionRequiredToWrite,
            AppLogic = AppLogic?.ToLegacy(),
            TaskIds = MetadataCopy.ToList(TaskIds, _taskIdsMissing),
            MaxSize = MaxSize,
            MaxCount = MaxCount,
            MinCount = MinCount,
            Grouping = Grouping,
            EnableFileScan = EnableFileScan,
            ValidationErrorOnPendingFileScan = ValidationErrorOnPendingFileScan,
            EnabledFileAnalysers = MetadataCopy.ToList(EnabledFileAnalysers, _enabledFileAnalysersMissing),
            EnabledFileValidators = MetadataCopy.ToList(EnabledFileValidators, _enabledFileValidatorsMissing),
            AllowedKeysForUserDefinedMetadata = MetadataCopy.ToList(
                AllowedKeysForUserDefinedMetadata,
                _allowedKeysForUserDefinedMetadataMissing
            ),
        };
}
