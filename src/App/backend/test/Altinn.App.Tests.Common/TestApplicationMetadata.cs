using Altinn.App.Core.Models;
using Immutable = Altinn.App.Core.Models.Immutable;

namespace Altinn.App.Tests.Common;

/// <summary>
/// Makes the immutable application metadata from one a test builds in code.
/// </summary>
public static class TestApplicationMetadata
{
    /// <summary>
    /// Copies <paramref name="metadata"/> into the immutable type. A test that builds the metadata in code often
    /// leaves out the org, which a real file always has, so a missing org is set to the org of the id first.
    /// </summary>
    public static Immutable.ApplicationMetadata ToImmutable(ApplicationMetadata metadata)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        metadata.Org ??= metadata.AppIdentifier.Org;
        return Immutable.ApplicationMetadata.From(metadata);
    }
}
