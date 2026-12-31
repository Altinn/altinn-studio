using System.Collections.Immutable;
using Altinn.App.Core.Models.Layout;
using Immutable = Altinn.App.Core.Models.Immutable;

namespace Altinn.App.Core.Internal.App;

/// <summary>
/// The app's own files, read from memory and parsed once per version of the files.
/// </summary>
/// <remarks>
/// The files are loaded before the app starts. In Development they are reloaded when they change on disk, so read the
/// property when the value is needed rather than keeping it in a service that lives for the whole app. Read a property
/// once per operation when the operation needs the same version throughout. Every value is shared by every reader and
/// cannot be changed.
/// </remarks>
public interface IAppFiles
{
    /// <summary>
    /// <c>config/applicationmetadata.json</c> with the runtime values the app adds: the frontend feature flags, the
    /// external API ids and the default <c>onEntry</c>. Code that needs the mutable
    /// <see cref="Models.ApplicationMetadata"/> takes a copy of its own with
    /// <see cref="Immutable.ApplicationMetadata.ToLegacy"/>.
    /// </summary>
    Immutable.ApplicationMetadata ApplicationMetadata { get; }

    /// <summary>
    /// <c>config/authorization/policy.xml</c> as a string.
    /// </summary>
    /// <exception cref="FileNotFoundException">When the app has no policy file.</exception>
    string PolicyAsString { get; }

    /// <summary>
    /// <c>config/process/process.bpmn</c> as a string.
    /// </summary>
    /// <exception cref="ApplicationConfigException">When the app has no process file.</exception>
    string ProcessDefinitionAsString { get; }

    /// <summary>
    /// The folders in <c>ui/</c> that have a <c>Settings.json</c> with a <c>defaultDataType</c>, with their parsed
    /// layouts, in folder order.
    /// </summary>
    ImmutableArray<UiFolderComponent> UiFolders { get; }
}
