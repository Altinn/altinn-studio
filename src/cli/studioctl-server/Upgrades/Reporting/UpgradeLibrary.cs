using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade;

/// <summary>The source declaration, the common package floor selected for the upgrade and the API package
/// resolved by the final restore. Each can be unknown independently of the other two.</summary>
internal sealed record UpgradeLibrary(
    FormsAppLibrary? Declared = null,
    SemanticVersion? Selected = null,
    SemanticVersion? Restored = null
);
