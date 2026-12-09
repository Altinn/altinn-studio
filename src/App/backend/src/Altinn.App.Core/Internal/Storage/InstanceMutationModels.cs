using Altinn.Platform.Storage.Interface.Enums;
using Altinn.Platform.Storage.Interface.Models;
using Newtonsoft.Json;

namespace Altinn.App.Core.Internal.Storage;

/// <summary>
/// The JSON body of a request to Storage's instance mutations endpoint.
/// </summary>
internal interface IStorageInstanceMutationBody;

internal sealed class StorageInstanceMutationRequest : IStorageInstanceMutationBody
{
    [JsonProperty(PropertyName = "expectedProcessStatus", NullValueHandling = NullValueHandling.Ignore)]
    public ProcessStatus? ExpectedProcessStatus { get; set; }

    [JsonProperty(PropertyName = "createDataElements")]
    public List<StorageInstanceMutationCreateDataElement> CreateDataElements { get; } = [];

    [JsonProperty(PropertyName = "updateDataElements")]
    public List<StorageInstanceMutationUpdateDataElement> UpdateDataElements { get; } = [];

    [JsonProperty(PropertyName = "deleteDataElements")]
    public List<StorageInstanceMutationDeleteDataElement> DeleteDataElements { get; } = [];

    [JsonProperty(PropertyName = "deleteInstance")]
    public StorageInstanceMutationDeleteInstance? DeleteInstance { get; set; }

    [JsonProperty(PropertyName = "dataValues")]
    public Dictionary<string, string?> DataValues { get; } = [];

    [JsonProperty(PropertyName = "presentationTexts")]
    public Dictionary<string, string?> PresentationTexts { get; } = [];

    [JsonProperty(PropertyName = "addCompleteConfirmation")]
    public bool AddCompleteConfirmation { get; set; }

    [JsonProperty(PropertyName = "processState")]
    public StorageInstanceMutationProcessStateUpdate? ProcessState { get; set; }
}

/// <summary>
/// The body of a prepare: an aggregate mutation's data writes, and a sign. Storage stages them under the caller's
/// token, hashing each signed element as the writes leave it, and commits nothing until the app commits them.
/// </summary>
internal sealed class StorageInstanceMutationPrepareRequest : IStorageInstanceMutationBody
{
    [JsonProperty(PropertyName = "createDataElements")]
    public required List<StorageInstanceMutationCreateDataElement> CreateDataElements { get; init; }

    [JsonProperty(PropertyName = "updateDataElements")]
    public required List<StorageInstanceMutationUpdateDataElement> UpdateDataElements { get; init; }

    [JsonProperty(PropertyName = "deleteDataElements")]
    public required List<StorageInstanceMutationDeleteDataElement> DeleteDataElements { get; init; }

    [JsonProperty(PropertyName = "dataValues")]
    public required Dictionary<string, string?> DataValues { get; init; }

    [JsonProperty(PropertyName = "presentationTexts")]
    public required Dictionary<string, string?> PresentationTexts { get; init; }

    [JsonProperty(PropertyName = "sign", NullValueHandling = NullValueHandling.Ignore)]
    public SignRequest? Sign { get; init; }

    /// <summary>
    /// The prepare of <paramref name="request"/>'s data writes, and <paramref name="sign"/>.
    /// </summary>
    public static StorageInstanceMutationPrepareRequest From(
        StorageInstanceMutationRequest request,
        SignRequest? sign
    ) =>
        new()
        {
            CreateDataElements = request.CreateDataElements,
            UpdateDataElements = request.UpdateDataElements,
            DeleteDataElements = request.DeleteDataElements,
            DataValues = request.DataValues,
            PresentationTexts = request.PresentationTexts,
            Sign = sign,
        };
}

internal sealed class StorageInstanceMutationPrepareResponse
{
    [JsonProperty(PropertyName = "id")]
    public Guid? Id { get; init; }

    [JsonProperty(PropertyName = "createdDataElementIds")]
    public List<Guid>? CreatedDataElementIds { get; init; }

    [JsonProperty(PropertyName = "instance")]
    public Instance? Instance { get; init; }

    [JsonProperty(PropertyName = "signDocument")]
    public SignDocument? SignDocument { get; init; }
}

/// <summary>
/// The body of the commit of a prepared mutation. It carries nothing else, so a Storage without prepared mutations
/// sees a request without operations and commits nothing.
/// </summary>
internal sealed class StorageInstanceMutationCommitPreparedRequest : IStorageInstanceMutationBody
{
    [JsonProperty(PropertyName = "expectedProcessStatus")]
    public required ProcessStatus ExpectedProcessStatus { get; init; }

    [JsonProperty(PropertyName = "commitPrepared")]
    public required StorageInstanceMutationCommitPrepared CommitPrepared { get; init; }
}

internal sealed class StorageInstanceMutationCommitPrepared
{
    [JsonProperty(PropertyName = "id")]
    public required Guid Id { get; init; }

    /// <summary>
    /// The processing claim: Storage writes the instance's current process with this status, and nothing else.
    /// </summary>
    [JsonProperty(PropertyName = "processStatus", NullValueHandling = NullValueHandling.Ignore)]
    public ProcessStatus? ProcessStatus { get; init; }
}

/// <summary>
/// A mutation Storage has prepared, which nobody sees until it is committed.
/// </summary>
/// <param name="Id">The prepared mutation's id, which the commit and the discard name.</param>
/// <param name="Instance">The instance as the commit will leave it, apart from the claim's process status.</param>
/// <param name="CreatedDataElementIds">The ids of the prepared creates, in their order. Not the sign document.</param>
/// <param name="SignDocument">The sign document of a prepare with a sign, whose id is its data element's in
/// <paramref name="Instance"/>.</param>
internal sealed record PreparedInstanceMutation(
    Guid Id,
    Instance Instance,
    IReadOnlyList<Guid> CreatedDataElementIds,
    SignDocument? SignDocument
);

internal sealed class StorageInstanceMutationCreateDataElement
{
    [JsonProperty(PropertyName = "dataType")]
    public required string DataType { get; init; }

    [JsonProperty(PropertyName = "contentPartName")]
    public required string ContentPartName { get; init; }

    [JsonProperty(PropertyName = "contentType")]
    public string? ContentType { get; init; }

    [JsonProperty(PropertyName = "filename")]
    public string? Filename { get; init; }

    [JsonProperty(PropertyName = "refs")]
    public List<Guid>? Refs { get; init; }

    [JsonProperty(PropertyName = "generatedFromTask")]
    public string? GeneratedFromTask { get; init; }

    [JsonProperty(PropertyName = "metadata")]
    public List<KeyValueEntry>? Metadata { get; init; }

    [JsonProperty(PropertyName = "userDefinedMetadata")]
    public List<KeyValueEntry>? UserDefinedMetadata { get; init; }

    [JsonProperty(PropertyName = "tags")]
    public List<string>? Tags { get; init; }
}

internal sealed class StorageInstanceMutationUpdateDataElement
{
    [JsonProperty(PropertyName = "dataElementId")]
    public required Guid DataElementId { get; init; }

    [JsonProperty(PropertyName = "contentPartName")]
    public required string ContentPartName { get; init; }

    [JsonProperty(PropertyName = "expectedCurrentBlobVersion")]
    public string? ExpectedCurrentBlobVersion { get; init; }

    [JsonProperty(PropertyName = "contentType")]
    public string? ContentType { get; init; }

    [JsonProperty(PropertyName = "filename")]
    public string? Filename { get; init; }

    [JsonProperty(PropertyName = "refs")]
    public List<Guid>? Refs { get; init; }

    [JsonProperty(PropertyName = "generatedFromTask")]
    public string? GeneratedFromTask { get; init; }

    [JsonProperty(PropertyName = "metadata")]
    public List<KeyValueEntry>? Metadata { get; init; }

    [JsonProperty(PropertyName = "userDefinedMetadata")]
    public List<KeyValueEntry>? UserDefinedMetadata { get; init; }

    [JsonProperty(PropertyName = "tags")]
    public List<string>? Tags { get; init; }

    [JsonProperty(PropertyName = "deleteStatus")]
    public DeleteStatus? DeleteStatus { get; init; }
}

internal sealed class StorageInstanceMutationDeleteDataElement
{
    [JsonProperty(PropertyName = "dataElementId")]
    public required Guid DataElementId { get; init; }
}

internal sealed class StorageInstanceMutationDeleteInstance
{
    [JsonProperty(PropertyName = "hard")]
    public required bool Hard { get; init; }
}

internal sealed class StorageInstanceMutationProcessStateUpdate
{
    [JsonProperty(PropertyName = "state")]
    public ProcessState? State { get; init; }

    [JsonProperty(PropertyName = "events")]
    public List<InstanceEvent>? Events { get; init; }
}

internal sealed class StorageInstanceMutationResponse
{
    [JsonProperty(PropertyName = "instance")]
    public Instance? Instance { get; init; }

    [JsonProperty(PropertyName = "createdDataElementIds")]
    public List<Guid>? CreatedDataElementIds { get; init; }

    [JsonProperty(PropertyName = "replayed")]
    public bool Replayed { get; init; }
}

internal sealed record StorageInstanceMutationContent(
    ReadOnlyMemory<byte> Bytes,
    string ContentType,
    string? Filename = null
)
{
    /// <summary>
    /// The content parts of a mutation that writes no content.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, StorageInstanceMutationContent> None = new Dictionary<
        string,
        StorageInstanceMutationContent
    >(StringComparer.Ordinal);
}

internal sealed record InstanceMutationWithStorageMetadata
{
    public InstanceMutationWithStorageMetadata(
        Instance instance,
        StorageVersionMetadata metadata,
        IReadOnlyList<Guid>? createdDataElementIds = null,
        bool replayed = false
    )
    {
        Instance = instance;
        Metadata = metadata;
        CreatedDataElementIds = createdDataElementIds ?? [];
        Replayed = replayed;
    }

    public Instance Instance { get; }

    public StorageVersionMetadata Metadata { get; }

    public IReadOnlyList<Guid> CreatedDataElementIds { get; }

    public bool Replayed { get; }
}
