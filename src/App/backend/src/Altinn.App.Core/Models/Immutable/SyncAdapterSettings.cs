using System.Diagnostics.CodeAnalysis;
using StorageModels = Altinn.Platform.Storage.Interface.Models;

namespace Altinn.App.Core.Models.Immutable;

/// <summary>
/// An immutable copy of <see cref="StorageModels.SyncAdapterSettings"/>, part of <see cref="ApplicationMetadata"/>.
/// </summary>
public sealed class SyncAdapterSettings
{
    /// <summary>
    /// Creates an empty copy, for an object initializer that sets every required property.
    /// </summary>
    public SyncAdapterSettings() { }

    /// <summary>
    /// Creates a copy of <paramref name="original"/> with all its values. An object initializer changes what it sets:
    /// <c>new SyncAdapterSettings(original) { ... }</c>.
    /// </summary>
    /// <param name="original">The copy to start from</param>
    [SetsRequiredMembers]
    public SyncAdapterSettings(SyncAdapterSettings original)
    {
        ArgumentNullException.ThrowIfNull(original);
        DisableSync = original.DisableSync;
        EnableUserSuppliedDialogId = original.EnableUserSuppliedDialogId;
        DisableCreate = original.DisableCreate;
        DisableDelete = original.DisableDelete;
        DisableAddActivities = original.DisableAddActivities;
        DisableAddTransmissions = original.DisableAddTransmissions;
        DisableSyncDueAt = original.DisableSyncDueAt;
        DisableSyncStatus = original.DisableSyncStatus;
        DisableMarkCompletedWhenConfirmed = original.DisableMarkCompletedWhenConfirmed;
        DisableSyncContentTitle = original.DisableSyncContentTitle;
        DisableSyncContentSummary = original.DisableSyncContentSummary;
        DisableSyncContentAdditionalInformation = original.DisableSyncContentAdditionalInformation;
        DisableSyncContentExtendedStatus = original.DisableSyncContentExtendedStatus;
        DisableSyncAttachments = original.DisableSyncAttachments;
        DisableSyncApiActions = original.DisableSyncApiActions;
        DisableSyncGuiActions = original.DisableSyncGuiActions;
    }

    /// <inheritdoc cref="StorageModels.SyncAdapterSettings.DisableSync"/>
    public required bool DisableSync { get; init; }

    /// <inheritdoc cref="StorageModels.SyncAdapterSettings.EnableUserSuppliedDialogId"/>
    public required bool EnableUserSuppliedDialogId { get; init; }

    /// <inheritdoc cref="StorageModels.SyncAdapterSettings.DisableCreate"/>
    public required bool DisableCreate { get; init; }

    /// <inheritdoc cref="StorageModels.SyncAdapterSettings.DisableDelete"/>
    public required bool DisableDelete { get; init; }

    /// <inheritdoc cref="StorageModels.SyncAdapterSettings.DisableAddActivities"/>
    public required bool DisableAddActivities { get; init; }

    /// <inheritdoc cref="StorageModels.SyncAdapterSettings.DisableAddTransmissions"/>
    public required bool DisableAddTransmissions { get; init; }

    /// <inheritdoc cref="StorageModels.SyncAdapterSettings.DisableSyncDueAt"/>
    public required bool DisableSyncDueAt { get; init; }

    /// <inheritdoc cref="StorageModels.SyncAdapterSettings.DisableSyncStatus"/>
    public required bool DisableSyncStatus { get; init; }

    /// <inheritdoc cref="StorageModels.SyncAdapterSettings.DisableMarkCompletedWhenConfirmed"/>
    public required bool DisableMarkCompletedWhenConfirmed { get; init; }

    /// <inheritdoc cref="StorageModels.SyncAdapterSettings.DisableSyncContentTitle"/>
    public required bool DisableSyncContentTitle { get; init; }

    /// <inheritdoc cref="StorageModels.SyncAdapterSettings.DisableSyncContentSummary"/>
    public required bool DisableSyncContentSummary { get; init; }

    /// <inheritdoc cref="StorageModels.SyncAdapterSettings.DisableSyncContentAdditionalInformation"/>
    public required bool DisableSyncContentAdditionalInformation { get; init; }

    /// <inheritdoc cref="StorageModels.SyncAdapterSettings.DisableSyncContentExtendedStatus"/>
    public required bool DisableSyncContentExtendedStatus { get; init; }

    /// <inheritdoc cref="StorageModels.SyncAdapterSettings.DisableSyncAttachments"/>
    public required bool DisableSyncAttachments { get; init; }

    /// <inheritdoc cref="StorageModels.SyncAdapterSettings.DisableSyncApiActions"/>
    public required bool DisableSyncApiActions { get; init; }

    /// <inheritdoc cref="StorageModels.SyncAdapterSettings.DisableSyncGuiActions"/>
    public required bool DisableSyncGuiActions { get; init; }

    /// <summary>
    /// Copies <paramref name="legacy"/>, which can change afterwards without changing the copy, or returns null.
    /// </summary>
    [return: NotNullIfNotNull(nameof(legacy))]
    public static SyncAdapterSettings? From(StorageModels.SyncAdapterSettings? legacy) =>
        legacy is null
            ? null
            : new SyncAdapterSettings
            {
                DisableSync = legacy.DisableSync,
                EnableUserSuppliedDialogId = legacy.EnableUserSuppliedDialogId,
                DisableCreate = legacy.DisableCreate,
                DisableDelete = legacy.DisableDelete,
                DisableAddActivities = legacy.DisableAddActivities,
                DisableAddTransmissions = legacy.DisableAddTransmissions,
                DisableSyncDueAt = legacy.DisableSyncDueAt,
                DisableSyncStatus = legacy.DisableSyncStatus,
                DisableMarkCompletedWhenConfirmed = legacy.DisableMarkCompletedWhenConfirmed,
                DisableSyncContentTitle = legacy.DisableSyncContentTitle,
                DisableSyncContentSummary = legacy.DisableSyncContentSummary,
                DisableSyncContentAdditionalInformation = legacy.DisableSyncContentAdditionalInformation,
                DisableSyncContentExtendedStatus = legacy.DisableSyncContentExtendedStatus,
                DisableSyncAttachments = legacy.DisableSyncAttachments,
                DisableSyncApiActions = legacy.DisableSyncApiActions,
                DisableSyncGuiActions = legacy.DisableSyncGuiActions,
            };

    /// <summary>
    /// A new legacy object with the values of this copy, on every call, for code that still needs the legacy type.
    /// The caller may change it; that does not change this copy.
    /// </summary>
    public StorageModels.SyncAdapterSettings ToLegacy() =>
        new()
        {
            DisableSync = DisableSync,
            EnableUserSuppliedDialogId = EnableUserSuppliedDialogId,
            DisableCreate = DisableCreate,
            DisableDelete = DisableDelete,
            DisableAddActivities = DisableAddActivities,
            DisableAddTransmissions = DisableAddTransmissions,
            DisableSyncDueAt = DisableSyncDueAt,
            DisableSyncStatus = DisableSyncStatus,
            DisableMarkCompletedWhenConfirmed = DisableMarkCompletedWhenConfirmed,
            DisableSyncContentTitle = DisableSyncContentTitle,
            DisableSyncContentSummary = DisableSyncContentSummary,
            DisableSyncContentAdditionalInformation = DisableSyncContentAdditionalInformation,
            DisableSyncContentExtendedStatus = DisableSyncContentExtendedStatus,
            DisableSyncAttachments = DisableSyncAttachments,
            DisableSyncApiActions = DisableSyncApiActions,
            DisableSyncGuiActions = DisableSyncGuiActions,
        };
}
