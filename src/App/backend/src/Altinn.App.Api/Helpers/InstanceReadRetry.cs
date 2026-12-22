using Altinn.App.Core.Internal.Data;

namespace Altinn.App.Api.Helpers;

/// <summary>
/// Repeats a request that reads an instance and its data when a save replaces some of the data in between.
/// </summary>
internal static class InstanceReadRetry
{
    // The stages of a service task can save right after each other, so the waits grow to outlast such a burst.
    private static readonly TimeSpan[] _delays =
    [
        TimeSpan.FromMilliseconds(50),
        TimeSpan.FromMilliseconds(100),
        TimeSpan.FromMilliseconds(200),
        TimeSpan.FromMilliseconds(400),
    ];

    internal static int MaxAttempts => _delays.Length + 1;

    /// <summary>
    /// Runs <paramref name="read"/>, and runs it again when it throws <see cref="InstanceStateConflictException"/>.
    /// The read must load the instance itself, so that the next attempt sees the save, and be safe to repeat.
    /// </summary>
    public static async Task<T> Run<T>(Func<Task<T>> read, ILogger logger, CancellationToken cancellationToken)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                return await read();
            }
            catch (InstanceStateConflictException exception)
            {
                // Storage's response body is in the inner exception, so the record has the conflict's own message.
                if (attempt == MaxAttempts)
                {
                    logger.LogWarning(
                        "Instance data changed during each of {MaxAttempts} attempts to read it: {Conflict}",
                        MaxAttempts,
                        exception.Message
                    );
                    throw;
                }

                logger.LogInformation(
                    "Reading the instance again after attempt {Attempt} of {MaxAttempts}: {Conflict}",
                    attempt,
                    MaxAttempts,
                    exception.Message
                );
            }

            await Task.Delay(_delays[attempt - 1], cancellationToken);
        }
    }
}
