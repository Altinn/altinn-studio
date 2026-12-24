using System;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Exceptions.SourceControl;
using Altinn.Studio.Designer.Models;
using Medallion.Threading;

namespace Altinn.Studio.Designer.Services.Locking;

internal sealed class LockService(IDistributedLockProvider lockProvider) : ILockService
{
    /// <inheritdoc/>
    public ValueTask<IDistributedSynchronizationHandle> LockOrg(
        AltinnOrgContext org,
        TimeSpan timeout,
        CancellationToken cancellationToken = default
    ) => lockProvider.AcquireLockAsync($"org_wide_lock_{org.Org}".ToLowerInvariant(), timeout, cancellationToken);

    /// <inheritdoc/>
    public ValueTask<IDistributedSynchronizationHandle> LockReleases(
        AltinnRepoContext app,
        TimeSpan timeout,
        CancellationToken cancellationToken = default
    ) => lockProvider.AcquireLockAsync($"releases_{app.Org}/{app.Repo}".ToLowerInvariant(), timeout, cancellationToken);

    /// <inheritdoc/>
    public async ValueTask<IDistributedSynchronizationHandle> LockCheckout(
        AltinnRepoEditingContext repo,
        TimeSpan timeout,
        CancellationToken cancellationToken = default
    )
    {
        try
        {
            return await lockProvider.AcquireLockAsync(
                $"{repo.Org}_{repo.Repo}_{repo.Developer}".ToLowerInvariant(),
                timeout,
                cancellationToken
            );
        }
        catch (TimeoutException exception)
        {
            throw new CheckoutBusyException(
                $"Something else is still working on {repo.Developer}'s checkout of {repo.Org}/{repo.Repo}.",
                exception
            );
        }
    }
}
