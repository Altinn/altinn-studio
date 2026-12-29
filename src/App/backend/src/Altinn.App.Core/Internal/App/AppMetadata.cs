using System.Text;
using Altinn.App.Core.Models;
using Immutable = Altinn.App.Core.Models.Immutable;

namespace Altinn.App.Core.Internal.App;

/// <summary>
/// Serves the app's configuration files from the current <see cref="AppFiles"/> snapshot. The application metadata,
/// with what the app adds at runtime, is parsed with the snapshot.
/// </summary>
internal sealed class AppMetadata : IAppMetadata
{
    private readonly AppFilesAccessor _appFiles;

    /// <param name="appFiles">The app resource files</param>
    public AppMetadata(AppFilesAccessor appFiles)
    {
        _appFiles = appFiles;
    }

    /// <inheritdoc />
    /// <remarks>
    /// A new copy of <see cref="ImmutableApplicationMetadata"/> on every read, so a reader that changes it changes
    /// only its own copy.
    /// </remarks>
    public ApplicationMetadata ApplicationMetadata =>
        _appFiles.Parsed.ApplicationMetadata.ToLegacy();

    /// <summary>
    /// The application metadata of the current snapshot, with what the app adds at runtime.
    /// </summary>
    internal Immutable.ApplicationMetadata ImmutableApplicationMetadata => _appFiles.Parsed.ApplicationMetadata;

    /// <inheritdoc />
    public string XacmlPolicy => Encoding.UTF8.GetString(_appFiles.Current.XacmlPolicy.Span);

    /// <inheritdoc />
    public string ProcessDefinition => Encoding.UTF8.GetString(_appFiles.Current.ProcessDefinition.Span);
}

/// <summary>
/// Reads the application metadata of <see cref="IAppMetadata"/> as an immutable copy.
/// </summary>
internal static class AppMetadataExtensions
{
    /// <summary>
    /// The application metadata with its runtime values, such as the feature flags and the external API ids, as an
    /// immutable copy. An app that registers its own <see cref="IAppMetadata"/> gets a copy of what it returns.
    /// </summary>
    public static Immutable.ApplicationMetadata GetImmutableApplicationMetadata(this IAppMetadata appMetadata) =>
        appMetadata is AppMetadata builtIn
            ? builtIn.ImmutableApplicationMetadata
            : Immutable.ApplicationMetadata.From(appMetadata.ApplicationMetadata);
}
