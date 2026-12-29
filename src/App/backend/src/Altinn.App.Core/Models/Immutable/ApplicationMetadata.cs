using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Models.Immutable.Utils;
using Altinn.Platform.Storage.Interface.Enums;
using AppModels = Altinn.App.Core.Models;
using StorageModels = Altinn.Platform.Storage.Interface.Models;

namespace Altinn.App.Core.Models.Immutable;

/// <summary>
/// An immutable copy of the app configuration in <see cref="AppModels.ApplicationMetadata"/>, with the properties it
/// inherits from <see cref="StorageModels.Application"/>, which every reader of an app files snapshot can share.
/// </summary>
/// <remarks>
/// <para>
/// It leaves out what Studio and Storage set on Storage's copy: the bookkeeping fields Storage sets when it saves the
/// application (Created, CreatedBy, LastChanged and LastChangedBy),
/// <see cref="StorageModels.Application.VersionId"/> and <see cref="StorageModels.Application.StorageAccountNumber"/>. It keeps the values the app adds at runtime, such as
/// <see cref="Features"/> and <see cref="ExternalApiIds"/>, when the legacy object it is copied from has them.
/// </para>
/// <para>
/// Each type it reaches has a mirror in this namespace with the same name: a sealed class with no base class, so code
/// that reads both uses a namespace alias. A mirror has the same properties, except that it spells
/// <see cref="PartyTypesAllowed.Organization"/> and <see cref="DataType.EnabledFileAnalyzers"/> correctly, has
/// <see cref="DataTypes"/>, <see cref="DataFields"/> and <see cref="PresentationFields"/> as
/// <see cref="ImmutableKeyedList{TKey,TValue}"/> by id, and leaves out the
/// fields above and every deprecated field, such as <c>taskId</c> and <c>enablePdfCreation</c> on a data type, which v9
/// apps cannot have. <see cref="From"/> refuses the misspelled <c>allowedContributers</c> when it lists anything. A
/// list or dictionary the file does not have is empty, and
/// <see cref="ToLegacy"/> gives it back as an empty one. Only lists where null means something
/// else, such as <see cref="DataType.AllowedContentTypes"/>, are nullable.
/// </para>
/// </remarks>
public sealed class ApplicationMetadata
{
    /// <summary>
    /// Creates an empty copy, for an object initializer that sets every required property.
    /// </summary>
    public ApplicationMetadata() { }

    /// <summary>
    /// Creates a copy of <paramref name="original"/> with all its values. An object initializer changes what it sets:
    /// <c>new ApplicationMetadata(original) { ... }</c>.
    /// </summary>
    /// <param name="original">The copy to start from</param>
    [SetsRequiredMembers]
    public ApplicationMetadata(ApplicationMetadata original)
    {
        ArgumentNullException.ThrowIfNull(original);
        Id = original.Id;
        Org = original.Org;
        Title = original.Title;
        ValidFrom = original.ValidFrom;
        ValidTo = original.ValidTo;
        ProcessId = original.ProcessId;
        DataTypes = original.DataTypes;
        PartyTypesAllowed = original.PartyTypesAllowed;
        AutoDeleteOnProcessEnd = original.AutoDeleteOnProcessEnd;
        PreventInstanceDeletionForDays = original.PreventInstanceDeletionForDays;
        PresentationFields = original.PresentationFields;
        DataFields = original.DataFields;
        EFormidling = original.EFormidling;
        OnEntry = original.OnEntry;
        MessageBoxConfig = original.MessageBoxConfig;
        CopyInstanceSettings = original.CopyInstanceSettings;
        ApiScopes = original.ApiScopes;
        DisallowUserInstantiation = original.DisallowUserInstantiation;
        Homepage = original.Homepage;
        Keywords = original.Keywords;
        Description = original.Description;
        Access = original.Access;
        ContactPoints = original.ContactPoints;
        Status = original.Status;
        Logo = original.Logo;
        Features = original.Features;
        AltinnNugetVersion = original.AltinnNugetVersion;
        PromptForParty = original.PromptForParty;
        ExternalApiIds = original.ExternalApiIds;
        UnmappedProperties = original.UnmappedProperties;
        OnProcessEnd = original.OnProcessEnd;
    }

    /// <inheritdoc cref="AppModels.ApplicationMetadata.Id"/>
    public required string Id
    {
        get;
        [System.Diagnostics.CodeAnalysis.MemberNotNull(nameof(AppIdentifier))]
        init
        {
            field = value;
            AppIdentifier = new AppModels.AppIdentifier(value);
        }
    }

    /// <summary>
    /// The org and app of <see cref="Id"/>, made once when it is set.
    /// </summary>
    public AppModels.AppIdentifier AppIdentifier { get; private init; }

    /// <inheritdoc cref="StorageModels.Application.Org"/>
    public required string Org { get; init; }

    /// <inheritdoc cref="StorageModels.Application.Title"/>
    /// <remarks>Empty when the file has none. Setting null throws.</remarks>
    public required ImmutableOrderedDictionary<string, string> Title
    {
        get;
        init => field = ImmutableCollectionGuard.NotNull(value);
    }

    /// <inheritdoc cref="StorageModels.Application.ValidFrom"/>
    public required DateTime? ValidFrom { get; init; }

    /// <inheritdoc cref="StorageModels.Application.ValidTo"/>
    public required DateTime? ValidTo { get; init; }

    /// <inheritdoc cref="StorageModels.Application.ProcessId"/>
    public required string? ProcessId { get; init; }

    /// <inheritdoc cref="StorageModels.Application.DataTypes"/>
    /// <remarks>
    /// In the order of the file, and by <see cref="DataType.Id"/>, which is unique. Empty when the file has none.
    /// Setting null throws.
    /// </remarks>
    public required ImmutableKeyedList<string, DataType> DataTypes
    {
        get;
        init => field = ImmutableCollectionGuard.NotNull(value);
    }

    /// <inheritdoc cref="StorageModels.Application.PartyTypesAllowed"/>
    public required PartyTypesAllowed? PartyTypesAllowed { get; init; }

    /// <inheritdoc cref="StorageModels.Application.AutoDeleteOnProcessEnd"/>
    public required bool AutoDeleteOnProcessEnd { get; init; }

    /// <inheritdoc cref="StorageModels.Application.PreventInstanceDeletionForDays"/>
    public required int? PreventInstanceDeletionForDays { get; init; }

    /// <inheritdoc cref="StorageModels.Application.PresentationFields"/>
    /// <remarks>
    /// In the order of the file, and by <see cref="DataField.Id"/>, which is unique. Empty when the file has none.
    /// Setting null throws.
    /// </remarks>
    public required ImmutableKeyedList<string, DataField> PresentationFields
    {
        get;
        init => field = ImmutableCollectionGuard.NotNull(value);
    }

    /// <inheritdoc cref="StorageModels.Application.DataFields"/>
    /// <remarks>
    /// In the order of the file, and by <see cref="DataField.Id"/>, which is unique. Empty when the file has none.
    /// Setting null throws.
    /// </remarks>
    public required ImmutableKeyedList<string, DataField> DataFields
    {
        get;
        init => field = ImmutableCollectionGuard.NotNull(value);
    }

    /// <inheritdoc cref="StorageModels.Application.EFormidling"/>
    public required EFormidlingContract? EFormidling { get; init; }

    /// <inheritdoc cref="AppModels.ApplicationMetadata.OnEntry"/>
    public required OnEntry? OnEntry { get; init; }

    /// <inheritdoc cref="StorageModels.Application.MessageBoxConfig"/>
    public required MessageBoxConfig? MessageBoxConfig { get; init; }

    /// <inheritdoc cref="StorageModels.Application.CopyInstanceSettings"/>
    public required CopyInstanceSettings? CopyInstanceSettings { get; init; }

    /// <inheritdoc cref="StorageModels.Application.ApiScopes"/>
    public required ApiScopesConfiguration? ApiScopes { get; init; }

    /// <inheritdoc cref="StorageModels.Application.DisallowUserInstantiation"/>
    public required bool DisallowUserInstantiation { get; init; }

    /// <inheritdoc cref="StorageModels.Application.Homepage"/>
    public required string? Homepage { get; init; }

    /// <inheritdoc cref="StorageModels.Application.Keywords"/>
    /// <remarks>Empty when the file has none. Setting a default array throws.</remarks>
    public required ImmutableArray<Keyword> Keywords
    {
        get;
        init => field = ImmutableCollectionGuard.NotDefault(value);
    }

    /// <inheritdoc cref="StorageModels.Application.Description"/>
    /// <remarks>Empty when the file has none. Setting null throws.</remarks>
    public required ImmutableOrderedDictionary<string, string> Description
    {
        get;
        init => field = ImmutableCollectionGuard.NotNull(value);
    }

    /// <inheritdoc cref="StorageModels.Application.Access"/>
    public required AppMetadataAccess? Access { get; init; }

    /// <inheritdoc cref="StorageModels.Application.ContactPoints"/>
    /// <remarks>Empty when the file has none. Setting a default array throws.</remarks>
    public required ImmutableArray<AppMetadataContactPoint> ContactPoints
    {
        get;
        init => field = ImmutableCollectionGuard.NotDefault(value);
    }

    /// <inheritdoc cref="StorageModels.Application.Status"/>
    public required AppStatus? Status { get; init; }

    /// <inheritdoc cref="AppModels.ApplicationMetadata.Logo"/>
    public required Logo? Logo { get; init; }

    /// <inheritdoc cref="AppModels.ApplicationMetadata.Features"/>
    /// <remarks>Empty when it has none. Setting null throws.</remarks>
    public required ImmutableOrderedDictionary<string, bool> Features
    {
        get;
        init => field = ImmutableCollectionGuard.NotNull(value);
    }

    /// <inheritdoc cref="AppModels.ApplicationMetadata.AltinnNugetVersion"/>
    public required string AltinnNugetVersion { get; init; }

    /// <inheritdoc cref="AppModels.ApplicationMetadata.PromptForParty"/>
    public required string? PromptForParty { get; init; }

    /// <inheritdoc cref="AppModels.ApplicationMetadata.ExternalApiIds"/>
    /// <remarks>Empty when it has none. Setting a default array throws.</remarks>
    public required ImmutableArray<string> ExternalApiIds
    {
        get;
        init => field = ImmutableCollectionGuard.NotDefault(value);
    }

    /// <summary>
    /// The properties of the file that no other property holds, in the order of the file. Each value is a
    /// <see cref="JsonElement"/> that owns its document, so it cannot change, or null for a JSON null.
    /// </summary>
    /// <remarks>Empty when the file has none. Setting null throws.</remarks>
    public required ImmutableOrderedDictionary<string, JsonElement?> UnmappedProperties
    {
        get;
        init => field = ImmutableCollectionGuard.NotNull(value);
    }

    /// <inheritdoc cref="AppModels.ApplicationMetadata.OnProcessEnd"/>
    public required OnProcessEnd? OnProcessEnd { get; init; }

    /// <summary>
    /// Parses <c>config/applicationmetadata.json</c> with <see cref="ApplicationMetadataParser"/> and copies it.
    /// </summary>
    /// <exception cref="ApplicationConfigException">Thrown if the file is missing or cannot be deserialized, or a data
    /// type or field has no id or the same id as another.</exception>
    internal static ApplicationMetadata Parse(AppFiles appFiles) => From(ApplicationMetadataParser.Parse(appFiles));

    /// <summary>
    /// Copies <paramref name="legacy"/>, which can change afterwards without changing the copy.
    /// </summary>
    /// <exception cref="ApplicationConfigException">The id or the org is missing, a data type, field, keyword or
    /// contact point is null, a data type or field has no id or the same id as another, or another property that the
    /// copy cannot be without is null.</exception>
    public static ApplicationMetadata From(AppModels.ApplicationMetadata legacy)
    {
        ArgumentNullException.ThrowIfNull(legacy);
        return new ApplicationMetadata
        {
            Id = MetadataCopyChecks.Required(legacy.Id, "id"),
            Org = MetadataCopyChecks.Required(legacy.Org, "org"),
            Title = legacy.Title?.ToImmutableOrderedDictionary() ?? ImmutableOrderedDictionary<string, string>.Empty,
            ValidFrom = legacy.ValidFrom,
            ValidTo = legacy.ValidTo,
            ProcessId = legacy.ProcessId,
            DataTypes = MetadataCopyChecks.ToKeyed(
                legacy.DataTypes,
                "dataTypes",
                x => x.Id,
                x => DataType.From(x),
                x => x.Id
            ),
            PartyTypesAllowed = PartyTypesAllowed.From(legacy.PartyTypesAllowed),
            AutoDeleteOnProcessEnd = legacy.AutoDeleteOnProcessEnd,
            PreventInstanceDeletionForDays = legacy.PreventInstanceDeletionForDays,
            PresentationFields = MetadataCopyChecks.ToKeyed(
                legacy.PresentationFields,
                "presentationFields",
                x => x.Id,
                x => DataField.From(x),
                x => x.Id
            ),
            DataFields = MetadataCopyChecks.ToKeyed(
                legacy.DataFields,
                "dataFields",
                x => x.Id,
                x => DataField.From(x),
                x => x.Id
            ),
            EFormidling = EFormidlingContract.From(legacy.EFormidling),
            OnEntry = OnEntry.From(legacy.OnEntry),
            MessageBoxConfig = MessageBoxConfig.From(legacy.MessageBoxConfig),
            CopyInstanceSettings = CopyInstanceSettings.From(legacy.CopyInstanceSettings),
            ApiScopes = ApiScopesConfiguration.From(legacy.ApiScopes),
            DisallowUserInstantiation = legacy.DisallowUserInstantiation,
            Homepage = legacy.Homepage,
            Keywords = MetadataCopyChecks.ToImmutableWithoutNulls(legacy.Keywords, "keywords", x => Keyword.From(x)),
            Description =
                legacy.Description?.ToImmutableOrderedDictionary() ?? ImmutableOrderedDictionary<string, string>.Empty,
            Access = AppMetadataAccess.From(legacy.Access),
            ContactPoints = MetadataCopyChecks.ToImmutableWithoutNulls(
                legacy.ContactPoints,
                "contactPoints",
                x => AppMetadataContactPoint.From(x)
            ),
            Status = legacy.Status,
            Logo = Logo.From(legacy.Logo),
            Features =
                legacy.Features?.ToImmutableOrderedDictionary() ?? ImmutableOrderedDictionary<string, bool>.Empty,
            AltinnNugetVersion = MetadataCopyChecks.Required(legacy.AltinnNugetVersion, "altinnNugetVersion"),
            PromptForParty = legacy.PromptForParty,
            ExternalApiIds = [.. legacy.ExternalApiIds ?? []],
            OnProcessEnd = OnProcessEnd.From(legacy.OnProcessEnd),
            UnmappedProperties = CopyUnmappedProperties(legacy.UnmappedProperties),
        };
    }

    /// <summary>
    /// A new <see cref="AppModels.ApplicationMetadata"/> on every call, equal to the one it was copied from apart from
    /// the properties it leaves out, which the caller may change.
    /// </summary>
    public AppModels.ApplicationMetadata ToLegacy() =>
        new(Id)
        {
            Org = Org,
            Title = Title.ToDictionary(),
            ValidFrom = ValidFrom,
            ValidTo = ValidTo,
            ProcessId = ProcessId,
            DataTypes = [.. DataTypes.Items.Select(x => x.ToLegacy())],
            PartyTypesAllowed = PartyTypesAllowed?.ToLegacy(),
            AutoDeleteOnProcessEnd = AutoDeleteOnProcessEnd,
            PreventInstanceDeletionForDays = PreventInstanceDeletionForDays,
            PresentationFields = [.. PresentationFields.Items.Select(x => x.ToLegacy())],
            DataFields = [.. DataFields.Items.Select(x => x.ToLegacy())],
            EFormidling = EFormidling?.ToLegacy(),
            OnEntry = OnEntry?.ToLegacy(),
            MessageBoxConfig = MessageBoxConfig?.ToLegacy(),
            CopyInstanceSettings = CopyInstanceSettings?.ToLegacy(),
            ApiScopes = ApiScopes?.ToLegacy(),
            DisallowUserInstantiation = DisallowUserInstantiation,
            Homepage = Homepage,
            Keywords = [.. Keywords.Select(x => x.ToLegacy())],
            Description = Description.ToDictionary(),
            Access = Access?.ToLegacy(),
            ContactPoints = [.. ContactPoints.Select(x => x.ToLegacy())],
            Status = Status,
            Logo = Logo?.ToLegacy(),
            Features = Features.ToDictionary(),
            AltinnNugetVersion = AltinnNugetVersion,
            PromptForParty = PromptForParty,
            ExternalApiIds = [.. ExternalApiIds],
            OnProcessEnd = OnProcessEnd?.ToLegacy(),
            UnmappedProperties = ToLegacyUnmappedProperties(UnmappedProperties),
        };

    /// <summary>
    /// The parser puts a <see cref="JsonElement"/> in each value, or null for a JSON null. A value set in code is
    /// serialized the way the legacy type would serialize it.
    /// </summary>
    private static ImmutableOrderedDictionary<string, JsonElement?> CopyUnmappedProperties(
        Dictionary<string, object>? unmapped
    )
    {
        if (unmapped is null)
        {
            return ImmutableOrderedDictionary<string, JsonElement?>.Empty;
        }

        return ImmutableOrderedDictionary.CreateRange(
            unmapped.Select(p =>
                KeyValuePair.Create(
                    p.Key,
                    p.Value switch
                    {
                        null => (JsonElement?)null,
                        JsonElement element => element.Clone(),
                        var value => JsonSerializer.SerializeToElement(value),
                    }
                )
            ),
            unmapped.Comparer
        );
    }

    private static Dictionary<string, object> ToLegacyUnmappedProperties(
        ImmutableOrderedDictionary<string, JsonElement?> unmapped
    )
    {
        var result = new Dictionary<string, object>();
        foreach (var (key, value) in unmapped)
        {
            // ! The parser puts null in the legacy dictionary for a JSON null, though its values are not nullable
            result.Add(key, value is { } element ? element : null!);
        }

        return result;
    }
}
