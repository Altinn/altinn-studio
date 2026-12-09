using Altinn.Platform.Storage.Interface.Models;

namespace Altinn.Platform.Storage.Models;

/// <summary>
/// A sign document staged for a prepared mutation.
/// </summary>
/// <param name="Staged">The staged sign document.</param>
/// <param name="StagedBlobVersionId">The blob version the staged sign document was written to, which Storage keeps in
/// its staged data element.</param>
/// <param name="Content">The sign document that <paramref name="Staged"/> holds.</param>
/// <param name="ReplacedSignDocuments">The signee's earlier sign documents of the same data type, which the
/// mutation deletes.</param>
public sealed record PreparedSignDocument(
    DataElement Staged,
    string StagedBlobVersionId,
    SignDocument Content,
    IReadOnlyList<DataElement> ReplacedSignDocuments
);
