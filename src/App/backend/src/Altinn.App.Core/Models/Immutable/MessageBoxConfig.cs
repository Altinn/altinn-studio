using System.Diagnostics.CodeAnalysis;
using StorageModels = Altinn.Platform.Storage.Interface.Models;

namespace Altinn.App.Core.Models.Immutable;

/// <summary>
/// An immutable copy of <see cref="StorageModels.MessageBoxConfig"/>, part of <see cref="ApplicationMetadata"/>.
/// </summary>
internal sealed class MessageBoxConfig
{
    private MessageBoxConfig(StorageModels.MessageBoxConfig legacy)
    {
        HideSettings = HideSettings.From(legacy.HideSettings);
        SyncAdapterSettings = SyncAdapterSettings.From(legacy.SyncAdapterSettings);
    }

    /// <inheritdoc cref="StorageModels.MessageBoxConfig.HideSettings"/>
    public HideSettings? HideSettings { get; }

    /// <inheritdoc cref="StorageModels.MessageBoxConfig.SyncAdapterSettings"/>
    public SyncAdapterSettings? SyncAdapterSettings { get; }

    /// <summary>
    /// Copies <paramref name="legacy"/>, which can be changed afterwards without changing the copy; null when it is null.
    /// </summary>
    [return: NotNullIfNotNull(nameof(legacy))]
    internal static MessageBoxConfig? From(StorageModels.MessageBoxConfig? legacy) =>
        legacy is null ? null : new(legacy);

    /// <summary>
    /// A new mutable copy, equal to the one this was copied from.
    /// </summary>
    internal StorageModels.MessageBoxConfig ToLegacy() =>
        new() { HideSettings = HideSettings?.ToLegacy(), SyncAdapterSettings = SyncAdapterSettings?.ToLegacy() };
}
