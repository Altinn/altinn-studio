using Newtonsoft.Json;

namespace Altinn.Platform.Storage.Interface.Models;

// Copies of the prepared-mutation models of Storage.Interface, which the Storage.Interface package LocalTest uses does
// not have yet. Remove them, and InstanceMutationRequestWithCommitPrepared, once the package does.

/// <summary>
/// Request body for preparing a mutation of one instance: data writes, a sign, or both, that the caller makes now,
/// and that the app that owns the instance commits later with <see cref="InstanceMutationCommitPrepared"/>.
/// </summary>
public class InstanceMutationPrepareRequest
{
    /// <summary>
    /// Data elements to create, as in <see cref="InstanceMutationRequest.CreateDataElements"/>.
    /// </summary>
    [JsonProperty(PropertyName = "createDataElements")]
    public List<InstanceMutationCreateDataElement>? CreateDataElements { get; set; }

    /// <summary>
    /// Existing data elements to update, as in <see cref="InstanceMutationRequest.UpdateDataElements"/>.
    /// </summary>
    [JsonProperty(PropertyName = "updateDataElements")]
    public List<InstanceMutationUpdateDataElement>? UpdateDataElements { get; set; }

    /// <summary>
    /// Existing data elements to delete, as in <see cref="InstanceMutationRequest.DeleteDataElements"/>.
    /// </summary>
    [JsonProperty(PropertyName = "deleteDataElements")]
    public List<InstanceMutationDeleteDataElement>? DeleteDataElements { get; set; }

    /// <summary>
    /// DataValues entries to merge into the instance, as in <see cref="InstanceMutationRequest.DataValues"/>.
    /// </summary>
    [JsonProperty(PropertyName = "dataValues")]
    public Dictionary<string, string?>? DataValues { get; set; }

    /// <summary>
    /// PresentationTexts entries to merge into the instance, as in
    /// <see cref="InstanceMutationRequest.PresentationTexts"/>.
    /// </summary>
    [JsonProperty(PropertyName = "presentationTexts")]
    public Dictionary<string, string?>? PresentationTexts { get; set; }

    /// <summary>
    /// Optional sign by the caller, as the sign endpoint makes it. Storage hashes each listed data element as the
    /// prepared writes leave it.
    /// </summary>
    [JsonProperty(PropertyName = "sign")]
    public SignRequest? Sign { get; set; }
}

/// <summary>
/// Response body from preparing a mutation of one instance.
/// </summary>
public class InstanceMutationPrepareResponse
{
    /// <summary>
    /// Id of the prepared mutation, which a commit or a discard names.
    /// </summary>
    [JsonProperty(PropertyName = "id")]
    public Guid Id { get; set; }

    /// <summary>
    /// When the prepared mutation expires, after which it can no longer be committed.
    /// </summary>
    [JsonProperty(PropertyName = "expires")]
    public DateTime Expires { get; set; }

    /// <summary>
    /// The instance as it will be once the prepared mutation is committed, apart from the commit's process status.
    /// </summary>
    [JsonProperty(PropertyName = "instance")]
    public Instance? Instance { get; set; }

    /// <summary>
    /// Storage-generated ids for created data elements, in createDataElements request order. The sign document is
    /// not listed.
    /// </summary>
    [JsonProperty(PropertyName = "createdDataElementIds")]
    public List<string> CreatedDataElementIds { get; set; } = new List<string>();

    /// <summary>
    /// The content of the sign document, which is the instance's data element with the same id, when the prepare
    /// carried a sign.
    /// </summary>
    [JsonProperty(PropertyName = "signDocument")]
    public SignDocument? SignDocument { get; set; }
}

/// <summary>
/// Commit of a prepared mutation inside an instance mutation request.
/// </summary>
public class InstanceMutationCommitPrepared
{
    /// <summary>
    /// Id of the prepared mutation.
    /// </summary>
    [JsonProperty(PropertyName = "id")]
    public Guid Id { get; set; }

    /// <summary>
    /// Optional new process status, such as the processing claim. The instance keeps its current process with this
    /// status, so the commit cannot change the task.
    /// </summary>
    [JsonProperty(PropertyName = "processStatus")]
    public Altinn.Platform.Storage.Interface.Enums.ProcessStatus? ProcessStatus { get; set; }
}
