using System.Diagnostics.CodeAnalysis;
using StorageModels = Altinn.Platform.Storage.Interface.Models;

namespace Altinn.App.Core.Models.Immutable;

/// <summary>
/// An immutable copy of <see cref="StorageModels.ApplicationLogic"/>, part of <see cref="ApplicationMetadata"/>.
/// </summary>
internal sealed class ApplicationLogic
{
    private ApplicationLogic(StorageModels.ApplicationLogic legacy)
    {
        AutoCreate = legacy.AutoCreate;
        ClassRef = legacy.ClassRef;
        SchemaRef = legacy.SchemaRef;
        AllowAnonymousOnStateless = legacy.AllowAnonymousOnStateless;
        AutoDeleteOnProcessEnd = legacy.AutoDeleteOnProcessEnd;
        DisallowUserCreate = legacy.DisallowUserCreate;
        DisallowUserDelete = legacy.DisallowUserDelete;
        ShadowFields = ShadowFields.From(legacy.ShadowFields);
    }

    /// <inheritdoc cref="StorageModels.ApplicationLogic.AutoCreate"/>
    public bool? AutoCreate { get; }

    /// <inheritdoc cref="StorageModels.ApplicationLogic.ClassRef"/>
    public string? ClassRef { get; }

    /// <inheritdoc cref="StorageModels.ApplicationLogic.SchemaRef"/>
    public string? SchemaRef { get; }

    /// <inheritdoc cref="StorageModels.ApplicationLogic.AllowAnonymousOnStateless"/>
    public bool AllowAnonymousOnStateless { get; }

    /// <inheritdoc cref="StorageModels.ApplicationLogic.AutoDeleteOnProcessEnd"/>
    public bool AutoDeleteOnProcessEnd { get; }

    /// <inheritdoc cref="StorageModels.ApplicationLogic.DisallowUserCreate"/>
    public bool DisallowUserCreate { get; }

    /// <inheritdoc cref="StorageModels.ApplicationLogic.DisallowUserDelete"/>
    public bool DisallowUserDelete { get; }

    /// <inheritdoc cref="StorageModels.ApplicationLogic.ShadowFields"/>
    public ShadowFields? ShadowFields { get; }

    /// <summary>
    /// Copies <paramref name="legacy"/>, which can be changed afterwards without changing the copy; null when it is null.
    /// </summary>
    [return: NotNullIfNotNull(nameof(legacy))]
    internal static ApplicationLogic? From(StorageModels.ApplicationLogic? legacy) =>
        legacy is null ? null : new(legacy);

    /// <summary>
    /// A new mutable copy, equal to the one this was copied from.
    /// </summary>
    internal StorageModels.ApplicationLogic ToLegacy() =>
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
