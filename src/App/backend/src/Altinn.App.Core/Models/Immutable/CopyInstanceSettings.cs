using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using StorageModels = Altinn.Platform.Storage.Interface.Models;

namespace Altinn.App.Core.Models.Immutable;

/// <summary>
/// An immutable copy of <see cref="StorageModels.CopyInstanceSettings"/>, part of <see cref="ApplicationMetadata"/>.
/// </summary>
public sealed class CopyInstanceSettings
{
    /// <summary>
    /// Creates an empty copy, for an object initializer that sets every required property.
    /// </summary>
    public CopyInstanceSettings() { }

    /// <summary>
    /// Creates a copy of <paramref name="original"/> with all its values. An object initializer changes what it sets:
    /// <c>new CopyInstanceSettings(original) { ... }</c>.
    /// </summary>
    /// <param name="original">The copy to start from</param>
    [SetsRequiredMembers]
    public CopyInstanceSettings(CopyInstanceSettings original)
    {
        ArgumentNullException.ThrowIfNull(original);
        Enabled = original.Enabled;
        ExcludedDataTypes = original.ExcludedDataTypes;
        ExcludedDataFields = original.ExcludedDataFields;
        IncludeAttachments = original.IncludeAttachments;
        IncludeDueBefore = original.IncludeDueBefore;
        IncludedDataValues = original.IncludedDataValues;
        IncludedPresentationTexts = original.IncludedPresentationTexts;
    }

    /// <inheritdoc cref="StorageModels.CopyInstanceSettings.Enabled"/>
    public required bool Enabled { get; init; }

    /// <inheritdoc cref="StorageModels.CopyInstanceSettings.ExcludedDataTypes"/>
    /// <remarks>Empty when the file has none. Setting a default array throws.</remarks>
    public required ImmutableArray<string> ExcludedDataTypes
    {
        get;
        init => field = ImmutableCollectionGuard.NotDefault(value);
    }

    /// <inheritdoc cref="StorageModels.CopyInstanceSettings.ExcludedDataFields"/>
    /// <remarks>Empty when the file has none. Setting a default array throws.</remarks>
    public required ImmutableArray<string> ExcludedDataFields
    {
        get;
        init => field = ImmutableCollectionGuard.NotDefault(value);
    }

    /// <inheritdoc cref="StorageModels.CopyInstanceSettings.IncludeAttachments"/>
    public required bool IncludeAttachments { get; init; }

    /// <inheritdoc cref="StorageModels.CopyInstanceSettings.IncludeDueBefore"/>
    public required bool IncludeDueBefore { get; init; }

    /// <inheritdoc cref="StorageModels.CopyInstanceSettings.IncludedDataValues"/>
    /// <remarks>Empty when the file has none. Setting a default array throws.</remarks>
    public required ImmutableArray<string> IncludedDataValues
    {
        get;
        init => field = ImmutableCollectionGuard.NotDefault(value);
    }

    /// <inheritdoc cref="StorageModels.CopyInstanceSettings.IncludedPresentationTexts"/>
    /// <remarks>Empty when the file has none. Setting a default array throws.</remarks>
    public required ImmutableArray<string> IncludedPresentationTexts
    {
        get;
        init => field = ImmutableCollectionGuard.NotDefault(value);
    }

    /// <summary>
    /// Copies <paramref name="legacy"/>, which can change afterwards without changing the copy, or returns null.
    /// </summary>
    [return: NotNullIfNotNull(nameof(legacy))]
    public static CopyInstanceSettings? From(StorageModels.CopyInstanceSettings? legacy) =>
        legacy is null
            ? null
            : new CopyInstanceSettings
            {
                Enabled = legacy.Enabled,
                ExcludedDataTypes = MetadataCopy.ToImmutable(legacy.ExcludedDataTypes),
                ExcludedDataFields = MetadataCopy.ToImmutable(legacy.ExcludedDataFields),
                IncludeAttachments = legacy.IncludeAttachments,
                IncludeDueBefore = legacy.IncludeDueBefore,
                IncludedDataValues = MetadataCopy.ToImmutable(legacy.IncludedDataValues),
                IncludedPresentationTexts = MetadataCopy.ToImmutable(legacy.IncludedPresentationTexts),
            };

    /// <summary>
    /// A new legacy object with the values of this copy, on every call, for code that still needs the legacy type.
    /// The caller may change it; that does not change this copy.
    /// </summary>
    public StorageModels.CopyInstanceSettings ToLegacy() =>
        new()
        {
            Enabled = Enabled,
            ExcludedDataTypes = MetadataCopy.ToList(ExcludedDataTypes),
            ExcludedDataFields = MetadataCopy.ToList(ExcludedDataFields),
            IncludeAttachments = IncludeAttachments,
            IncludeDueBefore = IncludeDueBefore,
            IncludedDataValues = MetadataCopy.ToList(IncludedDataValues),
            IncludedPresentationTexts = MetadataCopy.ToList(IncludedPresentationTexts),
        };
}
