using Altinn.Platform.Storage.Interface.Models;
using Newtonsoft.Json;

namespace Altinn.Platform.Storage.Models;

/// <summary>
/// An aggregate mutation request with Storage's <c>commitPrepared</c>, which the <see cref="InstanceMutationRequest"/>
/// of the Storage.Interface package LocalTest uses does not have yet.
/// </summary>
public class InstanceMutationRequestWithCommitPrepared : InstanceMutationRequest
{
    /// <summary>
    /// Optional commit of a mutation that the prepare endpoint prepared. Only the app that owns the instance can
    /// commit, and the mutation can carry nothing else but <see cref="InstanceMutationRequest.ExpectedProcessStatus"/>.
    /// </summary>
    [JsonProperty(PropertyName = "commitPrepared")]
    public InstanceMutationCommitPrepared? CommitPrepared { get; set; }
}
