using System.Threading;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Services.Models;

namespace Altinn.Studio.Designer.Services.Interfaces;

/// <summary>Reads what a release records about the app, so the deploy and the runtime never read the app again.</summary>
public interface IReleaseAppReader
{
    /// <summary>Reads the app at a commit, and decides its runtime version.</summary>
    /// <exception cref="ReleaseAppException">The runtime version or <c>deployment/app.yaml</c> is not clear.</exception>
    Task<ReleaseApp> ReadAsync(string org, string app, string commit, CancellationToken cancellationToken);
}
