using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Models.Immutable.Utils;
using StorageModels = Altinn.Platform.Storage.Interface.Models;

namespace Altinn.App.Core.Models.Immutable;

/// <summary>
/// An immutable copy of <see cref="StorageModels.DataType"/>, part of <see cref="ApplicationMetadata"/>.
/// </summary>
public sealed class DataType
{
    /// <summary>
    /// Creates an empty copy, for an object initializer that sets every required property.
    /// </summary>
    public DataType() { }

    /// <summary>
    /// Creates a copy of <paramref name="original"/> with all its values. An object initializer changes what it sets:
    /// <c>new DataType(original) { ... }</c>.
    /// </summary>
    /// <param name="original">The copy to start from</param>
    [SetsRequiredMembers]
    public DataType(DataType original)
    {
        ArgumentNullException.ThrowIfNull(original);
        Id = original.Id;
        Description = original.Description;
        AllowedContentTypes = original.AllowedContentTypes;
        AllowedContributors = original.AllowedContributors;
        ActionRequiredToRead = original.ActionRequiredToRead;
        ActionRequiredToWrite = original.ActionRequiredToWrite;
        AppLogic = original.AppLogic;
        TaskIds = original.TaskIds;
        MaxSize = original.MaxSize;
        MaxCount = original.MaxCount;
        MinCount = original.MinCount;
        Grouping = original.Grouping;
        EnableFileScan = original.EnableFileScan;
        ValidationErrorOnPendingFileScan = original.ValidationErrorOnPendingFileScan;
        EnabledFileAnalyzers = original.EnabledFileAnalyzers;
        EnabledFileValidators = original.EnabledFileValidators;
        AllowedKeysForUserDefinedMetadata = original.AllowedKeysForUserDefinedMetadata;
    }

    /// <inheritdoc cref="StorageModels.DataType.Id"/>
    public required string Id { get; init; }

    /// <inheritdoc cref="StorageModels.DataType.Description"/>
    /// <remarks>Empty when the file has none. Setting null throws.</remarks>
    public required ImmutableOrderedDictionary<string, string> Description
    {
        get;
        init => field = ImmutableCollectionGuard.NotNull(value);
    }

    /// <inheritdoc cref="StorageModels.DataType.AllowedContentTypes"/>
    /// <remarks>
    /// Null when the file has none, which allows any content type, unlike an empty list. Setting a default array
    /// throws.
    /// </remarks>
    public required ImmutableArray<string>? AllowedContentTypes
    {
        get;
        init => field = ImmutableCollectionGuard.NotDefault(value);
    }

    /// <inheritdoc cref="StorageModels.DataType.AllowedContributors"/>
    /// <remarks>Empty when the file has none. Setting a default array throws.</remarks>
    public required ImmutableArray<string> AllowedContributors
    {
        get;
        init => field = ImmutableCollectionGuard.NotDefault(value);
    }

    /// <inheritdoc cref="StorageModels.DataType.ActionRequiredToRead"/>
    public required string? ActionRequiredToRead { get; init; }

    /// <inheritdoc cref="StorageModels.DataType.ActionRequiredToWrite"/>
    public required string? ActionRequiredToWrite { get; init; }

    /// <inheritdoc cref="StorageModels.DataType.AppLogic"/>
    public required ApplicationLogic? AppLogic { get; init; }

    /// <inheritdoc cref="StorageModels.DataType.TaskIds"/>
    /// <remarks>Empty when the file has none. Setting a default array throws.</remarks>
    public required ImmutableArray<string> TaskIds
    {
        get;
        init => field = ImmutableCollectionGuard.NotDefault(value);
    }

    /// <inheritdoc cref="StorageModels.DataType.MaxSize"/>
    public required int? MaxSize { get; init; }

    /// <inheritdoc cref="StorageModels.DataType.MaxCount"/>
    public required int MaxCount { get; init; }

    /// <inheritdoc cref="StorageModels.DataType.MinCount"/>
    public required int MinCount { get; init; }

    /// <inheritdoc cref="StorageModels.DataType.Grouping"/>
    public required string? Grouping { get; init; }

    /// <inheritdoc cref="StorageModels.DataType.EnableFileScan"/>
    public required bool EnableFileScan { get; init; }

    /// <inheritdoc cref="StorageModels.DataType.ValidationErrorOnPendingFileScan"/>
    public required bool ValidationErrorOnPendingFileScan { get; init; }

    /// <summary>
    /// The ids of the file analyzers to run on uploaded files. Storage spells the property with an s.
    /// </summary>
    /// <remarks>Empty when the file has none. Setting a default array throws.</remarks>
    public required ImmutableArray<string> EnabledFileAnalyzers
    {
        get;
        init => field = ImmutableCollectionGuard.NotDefault(value);
    }

    /// <inheritdoc cref="StorageModels.DataType.EnabledFileValidators"/>
    /// <remarks>Empty when the file has none. Setting a default array throws.</remarks>
    public required ImmutableArray<string> EnabledFileValidators
    {
        get;
        init => field = ImmutableCollectionGuard.NotDefault(value);
    }

    /// <inheritdoc cref="StorageModels.DataType.AllowedKeysForUserDefinedMetadata"/>
    /// <remarks>Empty when the file has none. Setting a default array throws.</remarks>
    public required ImmutableArray<string> AllowedKeysForUserDefinedMetadata
    {
        get;
        init => field = ImmutableCollectionGuard.NotDefault(value);
    }

#pragma warning disable CS0618 // Copied until Storage removes it
    /// <summary>
    /// Copies <paramref name="legacy"/>, which can change afterwards without changing the copy, or returns null.
    /// </summary>
    /// <exception cref="ApplicationConfigException"><paramref name="legacy"/> has a non-empty
    /// <c>allowedContributers</c>, the misspelling the mirror does not copy: dropping it would drop the writer
    /// restriction it sets, or has no id.</exception>
    [return: NotNullIfNotNull(nameof(legacy))]
    public static DataType? From(StorageModels.DataType? legacy)
    {
        if (legacy is null)
        {
            return null;
        }

        if (legacy.AllowedContributers is { Count: > 0 })
        {
            throw new ApplicationConfigException(
                $"Data type '{legacy.Id}' has allowedContributers, a misspelling that this version of the app backend "
                    + "no longer supports. Rename it to allowedContributors, and merge the values if both are set."
            );
        }

        return new DataType
        {
            Id = MetadataCopyChecks.Required(legacy.Id, "The id of a data type"),
            Description =
                legacy.Description?.ToImmutableOrderedDictionary() ?? ImmutableOrderedDictionary<string, string>.Empty,
            AllowedContentTypes = legacy.AllowedContentTypes is { } contentTypes ? [.. contentTypes] : null,
            AllowedContributors = [.. legacy.AllowedContributors ?? []],
            ActionRequiredToRead = legacy.ActionRequiredToRead,
            ActionRequiredToWrite = legacy.ActionRequiredToWrite,
            AppLogic = ApplicationLogic.From(legacy.AppLogic),
            TaskIds = [.. legacy.TaskIds ?? []],
            MaxSize = legacy.MaxSize,
            MaxCount = legacy.MaxCount,
            MinCount = legacy.MinCount,
            Grouping = legacy.Grouping,
            EnableFileScan = legacy.EnableFileScan,
            ValidationErrorOnPendingFileScan = legacy.ValidationErrorOnPendingFileScan,
            EnabledFileAnalyzers = [.. legacy.EnabledFileAnalysers ?? []],
            EnabledFileValidators = [.. legacy.EnabledFileValidators ?? []],
            AllowedKeysForUserDefinedMetadata = [.. legacy.AllowedKeysForUserDefinedMetadata ?? []],
        };
    }

    /// <summary>
    /// A new legacy object with the values of this copy, on every call, for code that still needs the legacy type.
    /// The caller may change it; that does not change this copy.
    /// </summary>
    public StorageModels.DataType ToLegacy() =>
        new()
        {
            Id = Id,
            Description = ToLanguageString(Description),
            AllowedContentTypes = AllowedContentTypes is { } contentTypes ? [.. contentTypes] : null,
            AllowedContributors = [.. AllowedContributors],
            ActionRequiredToRead = ActionRequiredToRead,
            ActionRequiredToWrite = ActionRequiredToWrite,
            AppLogic = AppLogic?.ToLegacy(),
            TaskIds = [.. TaskIds],
            MaxSize = MaxSize,
            MaxCount = MaxCount,
            MinCount = MinCount,
            Grouping = Grouping,
            EnableFileScan = EnableFileScan,
            ValidationErrorOnPendingFileScan = ValidationErrorOnPendingFileScan,
            EnabledFileAnalysers = [.. EnabledFileAnalyzers],
            EnabledFileValidators = [.. EnabledFileValidators],
            AllowedKeysForUserDefinedMetadata = [.. AllowedKeysForUserDefinedMetadata],
        };
#pragma warning restore CS0618

    private static StorageModels.LanguageString ToLanguageString(ImmutableOrderedDictionary<string, string> texts)
    {
        var result = new StorageModels.LanguageString();
        foreach (var (language, text) in texts)
        {
            result.Add(language, text);
        }

        return result;
    }
}
