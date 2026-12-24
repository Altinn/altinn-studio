using System;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Exceptions.SourceControl;
using Altinn.Studio.Designer.Models;
using Medallion.Threading;

namespace Altinn.Studio.Designer.Services.Locking;

/// <summary>
/// Locks that every Designer pod respects. They are not reentrant.
/// </summary>
public interface ILockService
{
    /// <summary>
    /// Takes the lock for what is done to an organization one at a time, such as deployments.
    /// </summary>
    /// <param name="org">The organization.</param>
    /// <param name="timeout">How long to wait for the lock.</param>
    /// <param name="cancellationToken">Stops the wait.</param>
    /// <exception cref="TimeoutException">Something else held the lock the whole time.</exception>
    ValueTask<IDistributedSynchronizationHandle> LockOrg(
        AltinnOrgContext org,
        TimeSpan timeout,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Takes the lock for creating releases of an app.
    /// </summary>
    /// <param name="app">The app.</param>
    /// <param name="timeout">How long to wait for the lock.</param>
    /// <param name="cancellationToken">Stops the wait.</param>
    /// <exception cref="TimeoutException">Something else held the lock the whole time.</exception>
    ValueTask<IDistributedSynchronizationHandle> LockReleases(
        AltinnRepoContext app,
        TimeSpan timeout,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Takes the lock on a developer's checkout. <see cref="Interfaces.Checkouts.IRepoCheckout"/> does so for its
    /// callers, so this is for code that works on the checkout in other ways.
    /// </summary>
    /// <param name="repo">The checkout.</param>
    /// <param name="timeout">How long to wait for the lock.</param>
    /// <param name="cancellationToken">Stops the wait.</param>
    /// <exception cref="CheckoutBusyException">Something else held the lock the whole time.</exception>
    ValueTask<IDistributedSynchronizationHandle> LockCheckout(
        AltinnRepoEditingContext repo,
        TimeSpan timeout,
        CancellationToken cancellationToken = default
    );
}
