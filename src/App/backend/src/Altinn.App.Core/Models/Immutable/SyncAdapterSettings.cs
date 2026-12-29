using System.Diagnostics.CodeAnalysis;
using StorageModels = Altinn.Platform.Storage.Interface.Models;

namespace Altinn.App.Core.Models.Immutable;

/// <summary>
/// An immutable copy of <see cref="StorageModels.SyncAdapterSettings"/>, part of <see cref="ApplicationMetadata"/>.
/// </summary>
internal sealed class SyncAdapterSettings
{
    private SyncAdapterSettings(StorageModels.SyncAdapterSettings legacy)
    {
        DisableSync = legacy.DisableSync;
        EnableUserSuppliedDialogId = legacy.EnableUserSuppliedDialogId;
        DisableCreate = legacy.DisableCreate;
        DisableDelete = legacy.DisableDelete;
        DisableAddActivities = legacy.DisableAddActivities;
        DisableAddTransmissions = legacy.DisableAddTransmissions;
        DisableSyncDueAt = legacy.DisableSyncDueAt;
        DisableSyncStatus = legacy.DisableSyncStatus;
        DisableMarkCompletedWhenConfirmed = legacy.DisableMarkCompletedWhenConfirmed;
        DisableSyncContentTitle = legacy.DisableSyncContentTitle;
        DisableSyncContentSummary = legacy.DisableSyncContentSummary;
        DisableSyncContentAdditionalInformation = legacy.DisableSyncContentAdditionalInformation;
        DisableSyncContentExtendedStatus = legacy.DisableSyncContentExtendedStatus;
        DisableSyncAttachments = legacy.DisableSyncAttachments;
        DisableSyncApiActions = legacy.DisableSyncApiActions;
        DisableSyncGuiActions = legacy.DisableSyncGuiActions;
    }

    /// <inheritdoc cref="StorageModels.SyncAdapterSettings.DisableSync"/>
    public bool DisableSync { get; }

    /// <inheritdoc cref="StorageModels.SyncAdapterSettings.EnableUserSuppliedDialogId"/>
    public bool EnableUserSuppliedDialogId { get; }

    /// <inheritdoc cref="StorageModels.SyncAdapterSettings.DisableCreate"/>
    public bool DisableCreate { get; }

    /// <inheritdoc cref="StorageModels.SyncAdapterSettings.DisableDelete"/>
    public bool DisableDelete { get; }

    /// <inheritdoc cref="StorageModels.SyncAdapterSettings.DisableAddActivities"/>
    public bool DisableAddActivities { get; }

    /// <inheritdoc cref="StorageModels.SyncAdapterSettings.DisableAddTransmissions"/>
    public bool DisableAddTransmissions { get; }

    /// <inheritdoc cref="StorageModels.SyncAdapterSettings.DisableSyncDueAt"/>
    public bool DisableSyncDueAt { get; }

    /// <inheritdoc cref="StorageModels.SyncAdapterSettings.DisableSyncStatus"/>
    public bool DisableSyncStatus { get; }

    /// <inheritdoc cref="StorageModels.SyncAdapterSettings.DisableMarkCompletedWhenConfirmed"/>
    public bool DisableMarkCompletedWhenConfirmed { get; }

    /// <inheritdoc cref="StorageModels.SyncAdapterSettings.DisableSyncContentTitle"/>
    public bool DisableSyncContentTitle { get; }

    /// <inheritdoc cref="StorageModels.SyncAdapterSettings.DisableSyncContentSummary"/>
    public bool DisableSyncContentSummary { get; }

    /// <inheritdoc cref="StorageModels.SyncAdapterSettings.DisableSyncContentAdditionalInformation"/>
    public bool DisableSyncContentAdditionalInformation { get; }

    /// <inheritdoc cref="StorageModels.SyncAdapterSettings.DisableSyncContentExtendedStatus"/>
    public bool DisableSyncContentExtendedStatus { get; }

    /// <inheritdoc cref="StorageModels.SyncAdapterSettings.DisableSyncAttachments"/>
    public bool DisableSyncAttachments { get; }

    /// <inheritdoc cref="StorageModels.SyncAdapterSettings.DisableSyncApiActions"/>
    public bool DisableSyncApiActions { get; }

    /// <inheritdoc cref="StorageModels.SyncAdapterSettings.DisableSyncGuiActions"/>
    public bool DisableSyncGuiActions { get; }

    /// <summary>
    /// Copies <paramref name="legacy"/>, which can be changed afterwards without changing the copy; null when it is null.
    /// </summary>
    [return: NotNullIfNotNull(nameof(legacy))]
    internal static SyncAdapterSettings? From(StorageModels.SyncAdapterSettings? legacy) =>
        legacy is null ? null : new(legacy);

    /// <summary>
    /// A new mutable copy, equal to the one this was copied from.
    /// </summary>
    internal StorageModels.SyncAdapterSettings ToLegacy() =>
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
