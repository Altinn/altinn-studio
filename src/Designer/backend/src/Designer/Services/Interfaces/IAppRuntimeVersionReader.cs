using System.Threading;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Services.Implementation.AppContract;

namespace Altinn.Studio.Designer.Services.Interfaces;

/// <summary>Decides the runtime version of a release, which the build records on the app's image.</summary>
public interface IAppRuntimeVersionReader
{
    /// <summary>Reads the app at a commit, and decides its runtime version.</summary>
    /// <exception cref="AppRuntimeVersionException">The runtime version is not clear.</exception>
    Task<AppRuntimeVersion> ReadAsync(string org, string app, string commit, CancellationToken cancellationToken);
}
