using System.Threading;
using System.Threading.Tasks;
using Altinn.Studio.Common.Domain.App;
using Altinn.Studio.Designer.Services.Models;

namespace Altinn.Studio.Designer.Services.Interfaces;

/// <summary>Accepts or refuses a release of an app, from the app's files at the release's commit.</summary>
public interface IReleaseAcceptor
{
    /// <summary>Accepts the release at a commit.</summary>
    /// <exception cref="ReleaseRefusedException">Studio refuses the release.</exception>
    Task<AcceptedRelease> Accept(string org, string app, string commit, CancellationToken cancellationToken);
}
