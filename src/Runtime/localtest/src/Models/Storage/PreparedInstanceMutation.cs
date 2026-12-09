using Altinn.Platform.Storage.Interface.Models;
using Altinn.Platform.Storage.Repository;

namespace Altinn.Platform.Storage.Models;

/// <summary>
/// A mutation that a caller prepared and that the app that owns the instance commits later, while the instance is
/// still at <paramref name="BaseVersions"/>.
/// </summary>
/// <param name="Id">The prepared mutation's id.</param>
/// <param name="InstanceGuid">The instance the mutation is for.</param>
/// <param name="BaseVersions">The instance's versions when the mutation was prepared.</param>
/// <param name="PreparedBy">The caller who prepared it, as <c>ClaimsPrincipalExtensions.GetCallerKey</c> names it.</param>
/// <param name="Expires">When the prepared mutation expires. Storage keeps it in its own column.</param>
/// <param name="Plan">What the commit applies.</param>
public sealed record PreparedInstanceMutation(
    Guid Id,
    Guid InstanceGuid,
    InstanceVersionResult BaseVersions,
    string PreparedBy,
    DateTime Expires,
    PreparedInstanceMutationPlan Plan
);

/// <summary>
/// The writes, events and post-commit work of a prepared mutation. Storage keeps the data element writes in the shape
/// its aggregate mutation function takes them; LocalTest keeps them in the shape its repository applies them. The plan
/// is stored with a format version: a change to this record or to that shape changes the format, and a commit treats
/// a plan stored in another format as gone, which the app takes as an abandoned prepare.
/// </summary>
/// <param name="CreateElements">The listed creates.</param>
/// <param name="UnlistedCreateElements">The sign document, created as the listed creates are but left out of the
/// created data element ids.</param>
/// <param name="UpdateElements">The updates.</param>
/// <param name="DeleteElements">The deletes.</param>
/// <param name="Events">The instance events, attributed to the caller who prepared the mutation.</param>
/// <param name="DataValues">The data values to merge into the instance.</param>
/// <param name="PresentationTexts">The presentation texts to merge into the instance.</param>
/// <param name="LastChangedBy">The caller who prepared the mutation, as the commit records the change.</param>
/// <param name="DeletedDataElementIds">The data elements the commit deletes.</param>
/// <param name="FileScans">The staged content to scan once the commit has made it visible.</param>
public sealed record PreparedInstanceMutationPlan(
    IReadOnlyList<DataElement> CreateElements,
    IReadOnlyList<DataElement> UnlistedCreateElements,
    IReadOnlyList<PreparedDataElementUpdate> UpdateElements,
    IReadOnlyList<PreparedDataElementDelete> DeleteElements,
    IReadOnlyList<InstanceEvent> Events,
    Dictionary<string, string?>? DataValues,
    Dictionary<string, string?>? PresentationTexts,
    string? LastChangedBy,
    IReadOnlyList<Guid> DeletedDataElementIds,
    IReadOnlyList<PreparedFileScan> FileScans
);

/// <summary>
/// A data element update of a prepared plan, with its properties by the names the repository applies them under.
/// </summary>
public sealed record PreparedDataElementUpdate(
    Guid DataElementId,
    Dictionary<string, object> Properties,
    string? ExpectedCurrentBlobVersion,
    bool IgnoreLock
);

/// <summary>
/// A data element delete of a prepared plan.
/// </summary>
public sealed record PreparedDataElementDelete(DataElement DataElement, bool IgnoreLock);

/// <summary>
/// Staged content of a prepared mutation that is scanned for malware once committed.
/// </summary>
/// <param name="DataElementId">The data element whose content is scanned.</param>
/// <param name="DataType">The data element's data type.</param>
/// <param name="BlobTimestamp">When the staged blob was written.</param>
public sealed record PreparedFileScan(Guid DataElementId, string DataType, DateTimeOffset BlobTimestamp);
