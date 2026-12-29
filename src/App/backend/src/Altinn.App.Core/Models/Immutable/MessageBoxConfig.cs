using System.Diagnostics.CodeAnalysis;
using StorageModels = Altinn.Platform.Storage.Interface.Models;

namespace Altinn.App.Core.Models.Immutable;

/// <summary>
/// An immutable copy of <see cref="StorageModels.MessageBoxConfig"/>, part of <see cref="ApplicationMetadata"/>.
/// </summary>
public sealed class MessageBoxConfig
{
    /// <summary>
    /// Creates an empty copy, for an object initializer that sets every required property.
    /// </summary>
    public MessageBoxConfig() { }

    /// <summary>
    /// Creates a copy of <paramref name="original"/> with all its values. An object initializer changes what it sets:
    /// <c>new MessageBoxConfig(original) { ... }</c>.
    /// </summary>
    /// <param name="original">The copy to start from</param>
    [SetsRequiredMembers]
    public MessageBoxConfig(MessageBoxConfig original)
    {
        ArgumentNullException.ThrowIfNull(original);
        HideSettings = original.HideSettings;
        SyncAdapterSettings = original.SyncAdapterSettings;
    }

    /// <inheritdoc cref="StorageModels.MessageBoxConfig.HideSettings"/>
    public required HideSettings? HideSettings { get; init; }

    /// <inheritdoc cref="StorageModels.MessageBoxConfig.SyncAdapterSettings"/>
    public required SyncAdapterSettings? SyncAdapterSettings { get; init; }

    /// <summary>
    /// Copies <paramref name="legacy"/>, which can change afterwards without changing the copy, or returns null.
    /// </summary>
    [return: NotNullIfNotNull(nameof(legacy))]
    public static MessageBoxConfig? From(StorageModels.MessageBoxConfig? legacy) =>
        legacy is null
            ? null
            : new MessageBoxConfig
            {
                HideSettings = HideSettings.From(legacy.HideSettings),
                SyncAdapterSettings = SyncAdapterSettings.From(legacy.SyncAdapterSettings),
            };

    /// <summary>
    /// A new legacy object with the values of this copy, on every call, for code that still needs the legacy type.
    /// The caller may change it; that does not change this copy.
    /// </summary>
    public StorageModels.MessageBoxConfig ToLegacy() =>
        new() { HideSettings = HideSettings?.ToLegacy(), SyncAdapterSettings = SyncAdapterSettings?.ToLegacy() };
}
