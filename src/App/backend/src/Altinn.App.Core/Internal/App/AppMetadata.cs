using System.Text;
using Altinn.App.Core.Models;

namespace Altinn.App.Core.Internal.App;

/// <summary>
/// Serves the app's configuration files from the current <see cref="AppFiles"/> snapshot. The application metadata,
/// with what the app adds at runtime, is parsed with the snapshot.
/// </summary>
internal sealed class AppMetadata : IAppMetadata
{
    private readonly AppFilesAccessor _appFiles;

    // The legacy copy of the application metadata of the parsed snapshot it was made from
    private volatile Tuple<ParsedAppFiles, ApplicationMetadata>? _legacy;

    /// <param name="appFiles">The app resource files</param>
    public AppMetadata(AppFilesAccessor appFiles)
    {
        _appFiles = appFiles;
    }

    /// <inheritdoc />
    /// <remarks>
    /// One copy per parsed snapshot, shared by every reader until the files or the runtime values change.
    /// </remarks>
    public ApplicationMetadata ApplicationMetadata
    {
        get
        {
            ParsedAppFiles parsed = _appFiles.Parsed;
            var legacy = _legacy;
            if (legacy is not null && ReferenceEquals(legacy.Item1, parsed))
            {
                return legacy.Item2;
            }

            var application = parsed.ApplicationMetadata.ToLegacy();
            _legacy = Tuple.Create(parsed, application);
            return application;
        }
    }

    /// <inheritdoc />
    public string XacmlPolicy => Encoding.UTF8.GetString(_appFiles.Current.XacmlPolicy.Span);

    /// <inheritdoc />
    public string ProcessDefinition => Encoding.UTF8.GetString(_appFiles.Current.ProcessDefinition.Span);
}
