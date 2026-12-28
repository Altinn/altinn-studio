using System.Threading;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Services.Models;

namespace Altinn.Studio.Designer.Services.Interfaces;

/// <summary>Accepts or refuses a release of an app, from the app's files at the release's commit.</summary>
public interface IReleaseAcceptor
{
    /// <summary>Accepts the release at the commit a branch, a tag or a commit SHA names now.</summary>
    /// <exception cref="ReleaseRefusedException">Studio refuses the release.</exception>
    /// <exception cref="ReleaseArchiveException">Gitea's archive of the commit cannot be read as one.</exception>
    Task<AcceptedCommit> Accept(string org, string app, string targetCommitish, CancellationToken cancellationToken);
}
