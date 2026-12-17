using Altinn.App.Api.Helpers;
using Altinn.App.Core.Internal.Data;
using Microsoft.Extensions.Logging.Abstractions;

namespace Altinn.App.Api.Tests.Helpers;

public class InstanceReadRetryTests
{
    [Fact]
    public async Task Run_ConflictInAllButLastAttempt_ReturnsResult()
    {
        int attempts = 0;

        int result = await InstanceReadRetry.Run(
            () =>
                ++attempts < InstanceReadRetry.MaxAttempts
                    ? Task.FromException<int>(CreateConflict())
                    : Task.FromResult(attempts),
            NullLogger.Instance,
            CancellationToken.None
        );

        Assert.Equal(InstanceReadRetry.MaxAttempts, result);
    }

    [Fact]
    public async Task Run_ConflictInEveryAttempt_ThrowsConflict()
    {
        int attempts = 0;

        await Assert.ThrowsAsync<DataElementContentConflictException>(() =>
            InstanceReadRetry.Run(
                () =>
                {
                    attempts++;
                    return Task.FromException<int>(CreateConflict());
                },
                NullLogger.Instance,
                CancellationToken.None
            )
        );

        Assert.Equal(InstanceReadRetry.MaxAttempts, attempts);
    }

    [Fact]
    public async Task Run_OtherException_DoesNotRetry()
    {
        int attempts = 0;

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            InstanceReadRetry.Run(
                () =>
                {
                    attempts++;
                    return Task.FromException<int>(new InvalidOperationException());
                },
                NullLogger.Instance,
                CancellationToken.None
            )
        );

        Assert.Equal(1, attempts);
    }

    private static DataElementContentConflictException CreateConflict() =>
        new("500600/0fc98a23-fe31-4ef5-8fb9-dd3f479354ce", Guid.NewGuid(), new InvalidOperationException("stale"));
}
