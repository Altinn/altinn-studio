using System;

namespace Altinn.Studio.Designer.Services.Locking;

/// <summary>
/// How long to wait for a lock.
/// </summary>
internal static class LockTimeouts
{
    /// <summary>
    /// For work a user waits for.
    /// </summary>
    public static readonly TimeSpan Request = TimeSpan.FromSeconds(30);
}
