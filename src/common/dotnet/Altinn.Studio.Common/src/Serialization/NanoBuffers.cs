using System;
using System.Buffers;

namespace Altinn.Studio.Common.Serialization;

/// <summary>
/// The arrays a reader works in, rented from the shared pool so that reading a document allocates none.
/// </summary>
internal static class NanoBuffers
{
    private const int MinimumSize = 64;

    /// <summary>Makes room for <paramref name="required"/> items, keeping the first <paramref name="used"/>.</summary>
    internal static void EnsureCapacity<T>(ref T[]? buffer, int used, int required)
    {
        if (buffer is not null && buffer.Length >= required)
        {
            return;
        }

        int size = Math.Max(Math.Max(required, MinimumSize), buffer is null ? 0 : buffer.Length * 2);
        T[] grown = ArrayPool<T>.Shared.Rent(size);
        if (buffer is not null)
        {
            Array.Copy(buffer, grown, used);
            ArrayPool<T>.Shared.Return(buffer);
        }

        buffer = grown;
    }

    internal static void Return<T>(ref T[]? buffer)
    {
        if (buffer is not null)
        {
            ArrayPool<T>.Shared.Return(buffer);
            buffer = null;
        }
    }
}
