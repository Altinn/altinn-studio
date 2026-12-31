using Altinn.App.Core.Models;

namespace Altinn.App.Core.Internal.App;

#pragma warning disable CS0618 // IAppMetadata is obsolete, and still registered for apps that have not moved to IAppFiles
/// <summary>
/// Serves <see cref="IAppMetadata"/> from <see cref="IAppFiles"/>, for apps that have not moved to it.
/// </summary>
internal sealed class AppMetadata : IAppMetadata
#pragma warning restore CS0618
{
    private readonly IAppFiles _appFiles;

    /// <param name="appFiles">The app files</param>
    public AppMetadata(IAppFiles appFiles)
    {
        _appFiles = appFiles;
    }

    /// <inheritdoc />
    /// <remarks>
    /// A new copy of <see cref="IAppFiles.ApplicationMetadata"/> on every read, so a reader that changes it changes
    /// only its own copy.
    /// </remarks>
    public ApplicationMetadata ApplicationMetadata => _appFiles.ApplicationMetadata.ToLegacy();

    /// <inheritdoc />
    public string XacmlPolicy => _appFiles.PolicyAsString;

    /// <inheritdoc />
    public string ProcessDefinition => _appFiles.ProcessDefinitionAsString;
}
