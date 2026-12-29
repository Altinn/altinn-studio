using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using StorageModels = Altinn.Platform.Storage.Interface.Models;

namespace Altinn.App.Core.Models.Immutable;

/// <summary>
/// An immutable copy of <see cref="StorageModels.CopyInstanceSettings"/>, part of <see cref="ApplicationMetadata"/>.
/// </summary>
internal sealed class CopyInstanceSettings
{
    private readonly bool _excludedDataTypesMissing;
    private readonly bool _excludedDataFieldsMissing;
    private readonly bool _includedDataValuesMissing;
    private readonly bool _includedPresentationTextsMissing;

    private CopyInstanceSettings(StorageModels.CopyInstanceSettings legacy)
    {
        Enabled = legacy.Enabled;
        ExcludedDataTypes = MetadataCopy.ToImmutable(legacy.ExcludedDataTypes, out _excludedDataTypesMissing);
        ExcludedDataFields = MetadataCopy.ToImmutable(legacy.ExcludedDataFields, out _excludedDataFieldsMissing);
        IncludeAttachments = legacy.IncludeAttachments;
        IncludeDueBefore = legacy.IncludeDueBefore;
        IncludedDataValues = MetadataCopy.ToImmutable(legacy.IncludedDataValues, out _includedDataValuesMissing);
        IncludedPresentationTexts = MetadataCopy.ToImmutable(
            legacy.IncludedPresentationTexts,
            out _includedPresentationTextsMissing
        );
    }

    /// <inheritdoc cref="StorageModels.CopyInstanceSettings.Enabled"/>
    public bool Enabled { get; }

    /// <inheritdoc cref="StorageModels.CopyInstanceSettings.ExcludedDataTypes"/>
    /// <remarks>Empty when the file has none.</remarks>
    public ImmutableArray<string> ExcludedDataTypes { get; }

    /// <inheritdoc cref="StorageModels.CopyInstanceSettings.ExcludedDataFields"/>
    /// <remarks>Empty when the file has none.</remarks>
    public ImmutableArray<string> ExcludedDataFields { get; }

    /// <inheritdoc cref="StorageModels.CopyInstanceSettings.IncludeAttachments"/>
    public bool IncludeAttachments { get; }

    /// <inheritdoc cref="StorageModels.CopyInstanceSettings.IncludeDueBefore"/>
    public bool IncludeDueBefore { get; }

    /// <inheritdoc cref="StorageModels.CopyInstanceSettings.IncludedDataValues"/>
    /// <remarks>Empty when the file has none.</remarks>
    public ImmutableArray<string> IncludedDataValues { get; }

    /// <inheritdoc cref="StorageModels.CopyInstanceSettings.IncludedPresentationTexts"/>
    /// <remarks>Empty when the file has none.</remarks>
    public ImmutableArray<string> IncludedPresentationTexts { get; }

    /// <summary>
    /// Copies <paramref name="legacy"/>, which can be changed afterwards without changing the copy; null when it is null.
    /// </summary>
    [return: NotNullIfNotNull(nameof(legacy))]
    internal static CopyInstanceSettings? From(StorageModels.CopyInstanceSettings? legacy) =>
        legacy is null ? null : new(legacy);

    /// <summary>
    /// A new mutable copy, equal to the one this was copied from.
    /// </summary>
    internal StorageModels.CopyInstanceSettings ToLegacy() =>
        new()
        {
            Enabled = Enabled,
            ExcludedDataTypes = MetadataCopy.ToList(ExcludedDataTypes, _excludedDataTypesMissing),
            ExcludedDataFields = MetadataCopy.ToList(ExcludedDataFields, _excludedDataFieldsMissing),
            IncludeAttachments = IncludeAttachments,
            IncludeDueBefore = IncludeDueBefore,
            IncludedDataValues = MetadataCopy.ToList(IncludedDataValues, _includedDataValuesMissing),
            IncludedPresentationTexts = MetadataCopy.ToList(
                IncludedPresentationTexts,
                _includedPresentationTextsMissing
            ),
        };
}
