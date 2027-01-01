using System.Collections.Immutable;
using System.Text;
using Altinn.App.Core.Models.Layout;
using Immutable = Altinn.App.Core.Models.Immutable;

namespace Altinn.App.Core.Internal.App;

/// <summary>
/// Serves <see cref="IAppFiles"/> from the current snapshot of <see cref="AppFilesAccessor"/>.
/// </summary>
internal sealed class AppFilesService : IAppFiles
{
    private readonly AppFilesAccessor _appFiles;

    /// <param name="appFiles">The app resource files</param>
    public AppFilesService(AppFilesAccessor appFiles)
    {
        _appFiles = appFiles;
    }

    /// <inheritdoc />
    public Immutable.ApplicationMetadata ApplicationMetadata => _appFiles.Parsed.ApplicationMetadata;

    /// <inheritdoc />
    public string PolicyAsString => Encoding.UTF8.GetString(_appFiles.Current.XacmlPolicy.Span);

    /// <inheritdoc />
    public string ProcessDefinitionAsString => Encoding.UTF8.GetString(_appFiles.Current.ProcessDefinition.Span);

    /// <inheritdoc />
    public ImmutableArray<UiFolderComponent> UiFolders => _appFiles.Parsed.UiFolders;
}
