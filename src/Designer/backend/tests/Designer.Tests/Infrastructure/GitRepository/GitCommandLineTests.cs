using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Infrastructure.GitRepository;
using LibGit2Sharp;
using Xunit;

namespace Designer.Tests.Infrastructure.GitRepository;

public sealed class GitCommandLineTests : IDisposable
{
    private readonly string _repositoryPath = Directory.CreateTempSubdirectory().FullName;
    private readonly GitCommandLine _git = new();

    public GitCommandLineTests()
    {
        Repository.Init(_repositoryPath);
    }

    [Fact]
    public async Task RunAsync_CompletesWhenGitSucceeds()
    {
        await _git.RunAsync(_repositoryPath, ["config", "core.bare"], TimeSpan.FromMinutes(1), CancellationToken.None);
    }

    [Fact]
    public async Task RunAsync_ThrowsWithGitsErrorWhenGitFails()
    {
        GitCommandException exception = await Assert.ThrowsAsync<GitCommandException>(() =>
            _git.RunAsync(
                _repositoryPath,
                ["rev-parse", "no-such-ref"],
                TimeSpan.FromMinutes(1),
                CancellationToken.None
            )
        );

        Assert.NotEqual(0, exception.ExitCode);
        Assert.Contains("no-such-ref", exception.StandardError);
    }

    [Fact]
    public async Task RunAsync_KillsGitAfterTheTimeout()
    {
        var stopwatch = Stopwatch.StartNew();

        await Assert.ThrowsAsync<TimeoutException>(() =>
            _git.RunAsync(
                _repositoryPath,
                ["-c", "alias.wait=!sleep 30", "wait"],
                TimeSpan.FromMilliseconds(500),
                CancellationToken.None
            )
        );

        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task RunAsync_KillsGitWhenCancelled()
    {
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
        var stopwatch = Stopwatch.StartNew();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            _git.RunAsync(
                _repositoryPath,
                ["-c", "alias.wait=!sleep 30", "wait"],
                TimeSpan.FromMinutes(1),
                cancellation.Token
            )
        );

        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(10));
    }

    public void Dispose()
    {
        Directory.Delete(_repositoryPath, recursive: true);
    }
}
