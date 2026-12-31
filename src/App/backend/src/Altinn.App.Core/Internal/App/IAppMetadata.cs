using Altinn.App.Core.Models;

namespace Altinn.App.Core.Internal.App;

/// <summary>
/// The app's own configuration files, read from memory. The values follow the files on disk in Development, so read
/// the property when the value is needed rather than keeping it in a service that lives for the whole app.
/// </summary>
/// <remarks>
/// Replaced by <see cref="IAppFiles"/>. The library no longer reads this interface, so an app's own implementation of
/// it does not change what the library sees.
/// </remarks>
[Obsolete(
    "Use IAppFiles. Its ApplicationMetadata is immutable; call ToLegacy() on it where the mutable ApplicationMetadata is needed."
)]
public interface IAppMetadata
{
    /// <summary>
    /// <c>config/applicationmetadata.json</c> with the runtime values the app adds: the frontend feature flags, the
    /// external api ids and the default <c>onEntry</c>. A new copy on every read.
    /// </summary>
    /// <exception cref="ApplicationConfigException">When the file does not deserialize.</exception>
    public ApplicationMetadata ApplicationMetadata { get; }

    /// <summary>
    /// <c>config/authorization/policy.xml</c> as a string.
    /// </summary>
    /// <exception cref="FileNotFoundException">When the app has no policy file.</exception>
    public string XacmlPolicy { get; }

    /// <summary>
    /// <c>config/process/process.bpmn</c> as a string.
    /// </summary>
    /// <exception cref="ApplicationConfigException">When the app has no process file.</exception>
    public string ProcessDefinition { get; }
}
