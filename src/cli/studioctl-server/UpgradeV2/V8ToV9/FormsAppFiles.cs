using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>The kinds of file a forms app has. A migration declares the ones it reads and edits.</summary>
internal static class FormsAppFiles
{
    public static readonly AppFile<FormsApplicationMetadataDocument> Metadata = new(
        AppPaths.Metadata,
        FormsApplicationMetadataDocument.TryParse
    );
}
