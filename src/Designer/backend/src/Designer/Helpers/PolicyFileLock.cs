using System;
using System.Collections.Concurrent;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Altinn.Studio.Designer.Helpers;

/// <summary>
/// One lock per policy file. Every write to a policy file takes it, so that a change that reads the file before it
/// writes it back cannot lose another write.
/// </summary>
public static class PolicyFileLock
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new(StringComparer.Ordinal);

    public static async Task<T> RunAsync<T>(string policyPath, Func<Task<T>> write)
    {
        SemaphoreSlim fileLock = _locks.GetOrAdd(Path.GetFullPath(policyPath), _ => new SemaphoreSlim(1, 1));
        await fileLock.WaitAsync();
        try
        {
            return await write();
        }
        finally
        {
            fileLock.Release();
        }
    }
}
