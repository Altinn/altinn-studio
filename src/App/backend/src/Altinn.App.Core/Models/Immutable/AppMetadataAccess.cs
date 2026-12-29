using System.Diagnostics.CodeAnalysis;
using Altinn.App.Core.Models.Immutable.Utils;
using StorageModels = Altinn.Platform.Storage.Interface.Models;

namespace Altinn.App.Core.Models.Immutable;

/// <summary>
/// An immutable copy of <see cref="StorageModels.AppMetadataAccess"/>, part of <see cref="ApplicationMetadata"/>.
/// </summary>
public sealed class AppMetadataAccess
{
    /// <summary>
    /// Creates an empty copy, for an object initializer that sets every required property.
    /// </summary>
    public AppMetadataAccess() { }

    /// <summary>
    /// Creates a copy of <paramref name="original"/> with all its values. An object initializer changes what it sets:
    /// <c>new AppMetadataAccess(original) { ... }</c>.
    /// </summary>
    /// <param name="original">The copy to start from</param>
    [SetsRequiredMembers]
    public AppMetadataAccess(AppMetadataAccess original)
    {
        ArgumentNullException.ThrowIfNull(original);
        RightDescription = original.RightDescription;
        Delegable = original.Delegable;
        Visible = original.Visible;
    }

    /// <inheritdoc cref="StorageModels.AppMetadataAccess.RightDescription"/>
    /// <remarks>Empty when the file has none. Setting null throws.</remarks>
    public required ImmutableOrderedDictionary<string, string> RightDescription
    {
        get;
        init => field = ImmutableCollectionGuard.NotNull(value);
    }

    /// <inheritdoc cref="StorageModels.AppMetadataAccess.Delegable"/>
    public required bool Delegable { get; init; }

    /// <inheritdoc cref="StorageModels.AppMetadataAccess.Visible"/>
    public required bool Visible { get; init; }

    /// <summary>
    /// Copies <paramref name="legacy"/>, which can change afterwards without changing the copy, or returns null.
    /// </summary>
    [return: NotNullIfNotNull(nameof(legacy))]
    public static AppMetadataAccess? From(StorageModels.AppMetadataAccess? legacy) =>
        legacy is null
            ? null
            : new AppMetadataAccess
            {
                RightDescription =
                    legacy.RightDescription?.ToImmutableOrderedDictionary()
                    ?? ImmutableOrderedDictionary<string, string>.Empty,
                Delegable = legacy.Delegable,
                Visible = legacy.Visible,
            };

    /// <summary>
    /// A new legacy object with the values of this copy, on every call, for code that still needs the legacy type.
    /// The caller may change it; that does not change this copy.
    /// </summary>
    public StorageModels.AppMetadataAccess ToLegacy() =>
        new()
        {
            RightDescription = RightDescription.ToDictionary(),
            Delegable = Delegable,
            Visible = Visible,
        };
}
