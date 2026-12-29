using System.Diagnostics.CodeAnalysis;
using StorageModels = Altinn.Platform.Storage.Interface.Models;

namespace Altinn.App.Core.Models.Immutable;

/// <summary>
/// An immutable copy of <see cref="StorageModels.ApplicationLogic"/>, part of <see cref="ApplicationMetadata"/>.
/// </summary>
public sealed class ApplicationLogic
{
    /// <summary>
    /// Creates an empty copy, for an object initializer that sets every required property.
    /// </summary>
    public ApplicationLogic() { }

    /// <summary>
    /// Creates a copy of <paramref name="original"/> with all its values. An object initializer changes what it sets:
    /// <c>new ApplicationLogic(original) { ... }</c>.
    /// </summary>
    /// <param name="original">The copy to start from</param>
    [SetsRequiredMembers]
    public ApplicationLogic(ApplicationLogic original)
    {
        ArgumentNullException.ThrowIfNull(original);
        AutoCreate = original.AutoCreate;
        ClassRef = original.ClassRef;
        SchemaRef = original.SchemaRef;
        AllowAnonymousOnStateless = original.AllowAnonymousOnStateless;
        AutoDeleteOnProcessEnd = original.AutoDeleteOnProcessEnd;
        DisallowUserCreate = original.DisallowUserCreate;
        DisallowUserDelete = original.DisallowUserDelete;
        ShadowFields = original.ShadowFields;
    }

    /// <inheritdoc cref="StorageModels.ApplicationLogic.AutoCreate"/>
    public required bool? AutoCreate { get; init; }

    /// <inheritdoc cref="StorageModels.ApplicationLogic.ClassRef"/>
    public required string? ClassRef { get; init; }

    /// <inheritdoc cref="StorageModels.ApplicationLogic.SchemaRef"/>
    public required string? SchemaRef { get; init; }

    /// <inheritdoc cref="StorageModels.ApplicationLogic.AllowAnonymousOnStateless"/>
    public required bool AllowAnonymousOnStateless { get; init; }

    /// <inheritdoc cref="StorageModels.ApplicationLogic.AutoDeleteOnProcessEnd"/>
    public required bool AutoDeleteOnProcessEnd { get; init; }

    /// <inheritdoc cref="StorageModels.ApplicationLogic.DisallowUserCreate"/>
    public required bool DisallowUserCreate { get; init; }

    /// <inheritdoc cref="StorageModels.ApplicationLogic.DisallowUserDelete"/>
    public required bool DisallowUserDelete { get; init; }

    /// <inheritdoc cref="StorageModels.ApplicationLogic.ShadowFields"/>
    public required ShadowFields? ShadowFields { get; init; }

    /// <summary>
    /// Copies <paramref name="legacy"/>, which can change afterwards without changing the copy, or returns null.
    /// </summary>
    [return: NotNullIfNotNull(nameof(legacy))]
    public static ApplicationLogic? From(StorageModels.ApplicationLogic? legacy) =>
        legacy is null
            ? null
            : new ApplicationLogic
            {
                AutoCreate = legacy.AutoCreate,
                ClassRef = legacy.ClassRef,
                SchemaRef = legacy.SchemaRef,
                AllowAnonymousOnStateless = legacy.AllowAnonymousOnStateless,
                AutoDeleteOnProcessEnd = legacy.AutoDeleteOnProcessEnd,
                DisallowUserCreate = legacy.DisallowUserCreate,
                DisallowUserDelete = legacy.DisallowUserDelete,
                ShadowFields = ShadowFields.From(legacy.ShadowFields),
            };

    /// <summary>
    /// A new legacy object with the values of this copy, on every call, for code that still needs the legacy type.
    /// The caller may change it; that does not change this copy.
    /// </summary>
    public StorageModels.ApplicationLogic ToLegacy() =>
        new()
        {
            AutoCreate = AutoCreate,
            ClassRef = ClassRef,
            SchemaRef = SchemaRef,
            AllowAnonymousOnStateless = AllowAnonymousOnStateless,
            AutoDeleteOnProcessEnd = AutoDeleteOnProcessEnd,
            DisallowUserCreate = DisallowUserCreate,
            DisallowUserDelete = DisallowUserDelete,
            ShadowFields = ShadowFields?.ToLegacy(),
        };
}
