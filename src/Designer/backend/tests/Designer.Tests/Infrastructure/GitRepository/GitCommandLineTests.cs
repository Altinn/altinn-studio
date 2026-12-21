using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Infrastructure.GitRepository;
using Designer.Tests.TestAttributes;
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

    [Fact]
    public async Task RunAsync_TimesOutWhenAChildOfGitKeepsItsOutputOpen()
    {
        var stopwatch = Stopwatch.StartNew();

        await Assert.ThrowsAsync<TimeoutException>(() =>
            _git.RunAsync(
                _repositoryPath,
                ["-c", "alias.orphan=!sleep 3 &", "orphan"],
                TimeSpan.FromMilliseconds(500),
                CancellationToken.None
            )
        );

        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(2));
    }

    // Windows has no SIGTERM, so GitCommandLine kills git there.
    [SkipOnOsPlatformsFact(OsPlatformConsts.Windows)]
    public async Task RunAsync_AsksGitToStopBeforeKillingIt()
    {
        string marker = Path.Combine(_repositoryPath, "terminated");

        await Assert.ThrowsAsync<TimeoutException>(() =>
            _git.RunAsync(
                _repositoryPath,
                ["-c", $"alias.wait=!trap 'touch {marker}; exit 1' TERM; sleep 30 & wait", "wait"],
                TimeSpan.FromMilliseconds(500),
                CancellationToken.None
            )
        );

        Assert.True(File.Exists(marker));
    }

    public void Dispose()
    {
        Directory.Delete(_repositoryPath, recursive: true);
    }
}
