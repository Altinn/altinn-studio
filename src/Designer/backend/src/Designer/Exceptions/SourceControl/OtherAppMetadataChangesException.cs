using System;

namespace Altinn.Studio.Designer.Exceptions.SourceControl;

/// <summary>
/// Thrown when committing the app status would also commit other uncommitted changes to applicationmetadata.json,
/// and the developer has not said whether to include or discard them.
/// </summary>
public class OtherAppMetadataChangesException()
    : Exception("applicationmetadata.json has uncommitted changes besides the app status.");
