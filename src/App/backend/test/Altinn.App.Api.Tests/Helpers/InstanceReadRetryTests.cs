using System.Net;
using Altinn.App.Api.Helpers;
using Altinn.App.Core.Helpers;
using Altinn.App.Core.Internal.Data;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging.Testing;

namespace Altinn.App.Api.Tests.Helpers;

public class InstanceReadRetryTests
{
    private const string StorageResponse = """{"title":"Precondition Failed","status":412,"traceId":"storage-trace"}""";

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
    public async Task Run_ConflictInEveryAttempt_LogsTheConflictWithoutStoragesResponse()
    {
        var logger = new FakeLogger();
        DataElementContentConflictException conflict = CreateConflict();

        await Assert.ThrowsAsync<DataElementContentConflictException>(() =>
            InstanceReadRetry.Run(() => Task.FromException<int>(conflict), logger, CancellationToken.None)
        );

        IReadOnlyList<FakeLogRecord> records = logger.Collector.GetSnapshot();
        Assert.Equal(InstanceReadRetry.MaxAttempts, records.Count);
        foreach (FakeLogRecord record in records)
        {
            Assert.Null(record.Exception);
            Assert.DoesNotContain("storage-trace", record.Message, StringComparison.Ordinal);
            foreach (KeyValuePair<string, string?> pair in record.StructuredState ?? [])
            {
                Assert.DoesNotContain("storage-trace", pair.Value ?? "", StringComparison.Ordinal);
            }
        }
        FakeLogRecord warning = Assert.Single(records, r => r.Level == LogLevel.Warning);
        Assert.Contains(new KeyValuePair<string, string?>("Conflict", conflict.Message), warning.StructuredState!);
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
        new(
            "500600/0fc98a23-fe31-4ef5-8fb9-dd3f479354ce",
            Guid.NewGuid(),
            new PlatformHttpException(
                HttpStatusCode.PreconditionFailed,
                $"412 - Precondition Failed - {StorageResponse}"
            )
        );
}
