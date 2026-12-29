using System.Collections.Immutable;
using System.Text.Json;
using Altinn.App.Core.Internal.App;
using Altinn.Platform.Storage.Interface.Enums;
using AppModels = Altinn.App.Core.Models;
using StorageModels = Altinn.Platform.Storage.Interface.Models;

namespace Altinn.App.Core.Models.Immutable;

/// <summary>
/// An immutable copy of <see cref="AppModels.ApplicationMetadata"/>, with the properties it inherits from
/// <see cref="StorageModels.Application"/> and <see cref="StorageModels.ChangableElement"/>, which every reader of an
/// app files snapshot can share. Each type it reaches has a mirror in this namespace with the same name and the same
/// properties, so code that reads both uses a namespace alias. A list or dictionary the file does not have is empty;
/// whether it was missing is kept only for <see cref="GetLegacyApplicationMetadata"/>, which gives code that needs the
/// public, mutable type a copy of its own.
/// </summary>
internal sealed class ApplicationMetadata
{
    private readonly bool _titleMissing;
    private readonly bool _dataTypesMissing;
    private readonly bool _presentationFieldsMissing;
    private readonly bool _dataFieldsMissing;
    private readonly bool _keywordsMissing;
    private readonly bool _descriptionMissing;
    private readonly bool _contactPointsMissing;
    private readonly bool _featuresMissing;
    private readonly bool _unmappedPropertiesMissing;
    private readonly bool _externalApiIdsMissing;

    private ApplicationMetadata(AppModels.ApplicationMetadata legacy)
    {
        Id = legacy.Id;
        AppIdentifier = legacy.AppIdentifier;
        VersionId = legacy.VersionId;
        Org = legacy.Org;
        Title = MetadataCopy.ToImmutable(legacy.Title, out _titleMissing);
        ValidFrom = legacy.ValidFrom;
        ValidTo = legacy.ValidTo;
        ProcessId = legacy.ProcessId;
        DataTypes = MetadataCopy.ToImmutable(legacy.DataTypes, d => DataType.From(d), out _dataTypesMissing);
        PartyTypesAllowed = PartyTypesAllowed.From(legacy.PartyTypesAllowed);
        AutoDeleteOnProcessEnd = legacy.AutoDeleteOnProcessEnd;
        PreventInstanceDeletionForDays = legacy.PreventInstanceDeletionForDays;
        PresentationFields = MetadataCopy.ToImmutable(
            legacy.PresentationFields,
            f => DataField.From(f),
            out _presentationFieldsMissing
        );
        DataFields = MetadataCopy.ToImmutable(legacy.DataFields, f => DataField.From(f), out _dataFieldsMissing);
        EFormidling = EFormidlingContract.From(legacy.EFormidling);
        OnEntry = OnEntry.From(legacy.OnEntry);
        MessageBoxConfig = MessageBoxConfig.From(legacy.MessageBoxConfig);
        CopyInstanceSettings = CopyInstanceSettings.From(legacy.CopyInstanceSettings);
        ApiScopes = ApiScopesConfiguration.From(legacy.ApiScopes);
        StorageAccountNumber = legacy.StorageAccountNumber;
        DisallowUserInstantiation = legacy.DisallowUserInstantiation;
        Homepage = legacy.Homepage;
        Keywords = MetadataCopy.ToImmutable(legacy.Keywords, k => Keyword.From(k), out _keywordsMissing);
        Description = MetadataCopy.ToImmutable(legacy.Description, out _descriptionMissing);
        Access = AppMetadataAccess.From(legacy.Access);
        ContactPoints = MetadataCopy.ToImmutable(
            legacy.ContactPoints,
            c => AppMetadataContactPoint.From(c),
            out _contactPointsMissing
        );
        Status = legacy.Status;
        Created = legacy.Created;
        CreatedBy = legacy.CreatedBy;
        LastChanged = legacy.LastChanged;
        LastChangedBy = legacy.LastChangedBy;
        Features = MetadataCopy.ToImmutable(legacy.Features, out _featuresMissing);
        Logo = Logo.From(legacy.Logo);
        AltinnNugetVersion = legacy.AltinnNugetVersion;
        UnmappedProperties = CopyUnmappedProperties(legacy.UnmappedProperties, out _unmappedPropertiesMissing);
        PromptForParty = legacy.PromptForParty;
        ExternalApiIds = MetadataCopy.ToImmutable(legacy.ExternalApiIds, out _externalApiIdsMissing);
        OnProcessEnd = OnProcessEnd.From(legacy.OnProcessEnd);
    }

    /// <inheritdoc cref="AppModels.ApplicationMetadata.Id"/>
    public string Id { get; }

    /// <inheritdoc cref="AppModels.ApplicationMetadata.AppIdentifier"/>
    public AppModels.AppIdentifier AppIdentifier { get; }

    /// <inheritdoc cref="StorageModels.Application.VersionId"/>
    public string? VersionId { get; }

    /// <inheritdoc cref="StorageModels.Application.Org"/>
    public string? Org { get; }

    /// <inheritdoc cref="StorageModels.Application.Title"/>
    /// <remarks>Empty when the file has none.</remarks>
    public ImmutableOrderedDictionary<string, string> Title { get; }

    /// <inheritdoc cref="StorageModels.Application.ValidFrom"/>
    public DateTime? ValidFrom { get; }

    /// <inheritdoc cref="StorageModels.Application.ValidTo"/>
    public DateTime? ValidTo { get; }

    /// <inheritdoc cref="StorageModels.Application.ProcessId"/>
    public string? ProcessId { get; }

    /// <inheritdoc cref="StorageModels.Application.DataTypes"/>
    /// <remarks>Empty when the file has none.</remarks>
    public ImmutableArray<DataType> DataTypes { get; }

    /// <inheritdoc cref="StorageModels.Application.PartyTypesAllowed"/>
    public PartyTypesAllowed? PartyTypesAllowed { get; }

    /// <inheritdoc cref="StorageModels.Application.AutoDeleteOnProcessEnd"/>
    public bool AutoDeleteOnProcessEnd { get; }

    /// <inheritdoc cref="StorageModels.Application.PreventInstanceDeletionForDays"/>
    public int? PreventInstanceDeletionForDays { get; }

    /// <inheritdoc cref="StorageModels.Application.PresentationFields"/>
    /// <remarks>Empty when the file has none.</remarks>
    public ImmutableArray<DataField> PresentationFields { get; }

    /// <inheritdoc cref="StorageModels.Application.DataFields"/>
    /// <remarks>Empty when the file has none.</remarks>
    public ImmutableArray<DataField> DataFields { get; }

    /// <inheritdoc cref="StorageModels.Application.EFormidling"/>
    public EFormidlingContract? EFormidling { get; }

    /// <inheritdoc cref="AppModels.ApplicationMetadata.OnEntry"/>
    public OnEntry? OnEntry { get; }

    /// <inheritdoc cref="StorageModels.Application.MessageBoxConfig"/>
    public MessageBoxConfig? MessageBoxConfig { get; }

    /// <inheritdoc cref="StorageModels.Application.CopyInstanceSettings"/>
    public CopyInstanceSettings? CopyInstanceSettings { get; }

    /// <inheritdoc cref="StorageModels.Application.ApiScopes"/>
    public ApiScopesConfiguration? ApiScopes { get; }

    /// <inheritdoc cref="StorageModels.Application.StorageAccountNumber"/>
    public int? StorageAccountNumber { get; }

    /// <inheritdoc cref="StorageModels.Application.DisallowUserInstantiation"/>
    public bool DisallowUserInstantiation { get; }

    /// <inheritdoc cref="StorageModels.Application.Homepage"/>
    public string? Homepage { get; }

    /// <inheritdoc cref="StorageModels.Application.Keywords"/>
    /// <remarks>Empty when the file has none.</remarks>
    public ImmutableArray<Keyword> Keywords { get; }

    /// <inheritdoc cref="StorageModels.Application.Description"/>
    /// <remarks>Empty when the file has none.</remarks>
    public ImmutableOrderedDictionary<string, string> Description { get; }

    /// <inheritdoc cref="StorageModels.Application.Access"/>
    public AppMetadataAccess? Access { get; }

    /// <inheritdoc cref="StorageModels.Application.ContactPoints"/>
    /// <remarks>Empty when the file has none.</remarks>
    public ImmutableArray<AppMetadataContactPoint> ContactPoints { get; }

    /// <inheritdoc cref="StorageModels.Application.Status"/>
    public AppStatus? Status { get; }

    /// <inheritdoc cref="StorageModels.ChangableElement.Created"/>
    public DateTime? Created { get; }

    /// <inheritdoc cref="StorageModels.ChangableElement.CreatedBy"/>
    public string? CreatedBy { get; }

    /// <inheritdoc cref="StorageModels.ChangableElement.LastChanged"/>
    public DateTime? LastChanged { get; }

    /// <inheritdoc cref="StorageModels.ChangableElement.LastChangedBy"/>
    public string? LastChangedBy { get; }

    /// <inheritdoc cref="AppModels.ApplicationMetadata.Features"/>
    /// <remarks>Empty when the file has none.</remarks>
    public ImmutableOrderedDictionary<string, bool> Features { get; }

    /// <inheritdoc cref="AppModels.ApplicationMetadata.Logo"/>
    public Logo? Logo { get; }

    /// <inheritdoc cref="AppModels.ApplicationMetadata.AltinnNugetVersion"/>
    public string AltinnNugetVersion { get; }

    /// <summary>
    /// The properties of the file that no other property holds, in the order of the file. Each value is a
    /// <see cref="JsonElement"/> that owns its document, so it cannot change, or null for a JSON null.
    /// </summary>
    /// <remarks>Empty when the file has none.</remarks>
    public ImmutableOrderedDictionary<string, JsonElement?> UnmappedProperties { get; }

    /// <inheritdoc cref="AppModels.ApplicationMetadata.PromptForParty"/>
    public string? PromptForParty { get; }

    /// <inheritdoc cref="AppModels.ApplicationMetadata.ExternalApiIds"/>
    /// <remarks>Empty when the file has none.</remarks>
    public ImmutableArray<string> ExternalApiIds { get; }

    /// <inheritdoc cref="AppModels.ApplicationMetadata.OnProcessEnd"/>
    public OnProcessEnd? OnProcessEnd { get; }

    /// <summary>
    /// Parses <c>config/applicationmetadata.json</c> with <see cref="ApplicationMetadataParser"/> and copies it.
    /// </summary>
    /// <exception cref="ApplicationConfigException">Thrown if the file is missing or cannot be deserialized.</exception>
    public static ApplicationMetadata Parse(AppFiles appFiles) => From(ApplicationMetadataParser.Parse(appFiles));

    /// <summary>
    /// Copies <paramref name="legacy"/>, which can be changed afterwards without changing the copy.
    /// </summary>
    public static ApplicationMetadata From(AppModels.ApplicationMetadata legacy)
    {
        ArgumentNullException.ThrowIfNull(legacy);
        return new ApplicationMetadata(legacy);
    }

    /// <summary>
    /// A new <see cref="AppModels.ApplicationMetadata"/> on every call, equal to the one it was copied from, which the caller
    /// may change.
    /// </summary>
    public AppModels.ApplicationMetadata GetLegacyApplicationMetadata() =>
        new(Id)
        {
            VersionId = VersionId,
            Org = Org,
            Title = MetadataCopy.ToDictionary(Title, _titleMissing),
            ValidFrom = ValidFrom,
            ValidTo = ValidTo,
            ProcessId = ProcessId,
            DataTypes = MetadataCopy.ToList(DataTypes, _dataTypesMissing, d => d?.ToLegacy()),
            PartyTypesAllowed = PartyTypesAllowed?.ToLegacy(),
            AutoDeleteOnProcessEnd = AutoDeleteOnProcessEnd,
            PreventInstanceDeletionForDays = PreventInstanceDeletionForDays,
            PresentationFields = MetadataCopy.ToList(
                PresentationFields,
                _presentationFieldsMissing,
                f => f?.ToLegacy()
            ),
            DataFields = MetadataCopy.ToList(DataFields, _dataFieldsMissing, f => f?.ToLegacy()),
            EFormidling = EFormidling?.ToLegacy(),
            OnEntry = OnEntry?.ToLegacy(),
            MessageBoxConfig = MessageBoxConfig?.ToLegacy(),
            CopyInstanceSettings = CopyInstanceSettings?.ToLegacy(),
            ApiScopes = ApiScopes?.ToLegacy(),
            StorageAccountNumber = StorageAccountNumber,
            DisallowUserInstantiation = DisallowUserInstantiation,
            Homepage = Homepage,
            Keywords = MetadataCopy.ToList(Keywords, _keywordsMissing, k => k?.ToLegacy()),
            Description = MetadataCopy.ToDictionary(Description, _descriptionMissing),
            Access = Access?.ToLegacy(),
            ContactPoints = MetadataCopy.ToList(ContactPoints, _contactPointsMissing, c => c?.ToLegacy()),
            Status = Status,
            Created = Created,
            CreatedBy = CreatedBy,
            LastChanged = LastChanged,
            LastChangedBy = LastChangedBy,
            Features = MetadataCopy.ToDictionary(Features, _featuresMissing),
            Logo = Logo?.ToLegacy(),
            AltinnNugetVersion = AltinnNugetVersion,
            UnmappedProperties = ToLegacyUnmappedProperties(UnmappedProperties, _unmappedPropertiesMissing),
            PromptForParty = PromptForParty,
            ExternalApiIds = MetadataCopy.ToArray(ExternalApiIds, _externalApiIdsMissing),
            OnProcessEnd = OnProcessEnd?.ToLegacy(),
        };

    /// <summary>
    /// The parser puts a <see cref="JsonElement"/> in each value, or null for a JSON null. A value set in code is
    /// serialized the way the legacy type would serialize it.
    /// </summary>
    private static ImmutableOrderedDictionary<string, JsonElement?> CopyUnmappedProperties(
        Dictionary<string, object>? unmapped,
        out bool missing
    )
    {
        missing = unmapped is null;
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

    private static Dictionary<string, object>? ToLegacyUnmappedProperties(
        ImmutableOrderedDictionary<string, JsonElement?> unmapped,
        bool missing
    )
    {
        if (missing)
        {
            return null;
        }

        var result = new Dictionary<string, object>();
        foreach (var (key, value) in unmapped)
        {
            // ! The parser puts null in the legacy dictionary for a JSON null, though its values are not nullable
            result.Add(key, value is { } element ? element : null!);
        }

        return result;
    }
}
