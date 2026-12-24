#nullable disable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Configuration;
using Altinn.Studio.Designer.Constants;
using Altinn.Studio.Designer.Factories;
using Altinn.Studio.Designer.Models;
using Altinn.Studio.Designer.Services.Implementation.Checkouts;
using Altinn.Studio.Designer.Services.Interfaces;
using Altinn.Studio.Designer.Services.Locking;
using Designer.Tests.Utils;
using LibGit2Sharp;
using Medallion.Threading.FileSystem;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace Designer.Tests.Services.Checkouts;

/// <summary>
/// Real repositories to test git operations on: a developer's checkout, the repository in Gitea it is a clone of, and
/// the clone of a collaborator who pushes to the same repository.
/// </summary>
public abstract class CheckoutTestsBase : IDisposable
{
    protected readonly string _org = "ttd";
    protected readonly string _developer = "testUser";
    protected string _repoDir;
    private readonly List<string> _extraDirsToCleanUp = [];
    private readonly string _lockDirectory = Directory.CreateTempSubdirectory("checkout-locks").FullName;

    internal ServiceRepositorySettings Settings { get; }
    internal GitRemote Remote { get; }
    internal CheckoutGit Git { get; }
    internal LockService Locks { get; }
    internal AltinnGitRepositoryFactory Files { get; }

    protected CheckoutTestsBase()
    {
        Settings = new ServiceRepositorySettings
        {
            RepositoryLocation = TestDataHelper.GetTestDataRepositoriesRootDirectory(),
            RepositoryBaseURL = new Uri(
                TestDataHelper.GetTestDataRemoteRepositoryRootDirectory() + Path.DirectorySeparatorChar
            ).AbsoluteUri,
        };
        Remote = new GitRemote(
            Settings,
            Mock.Of<IGitServerAuthHeadersProvider>(p => p.GetAuthHeaders() == new Dictionary<string, string>())
        );
        Git = new CheckoutGit(Settings, Remote, NullLogger<CheckoutGit>.Instance);
        Locks = new LockService(new FileDistributedSynchronizationProvider(new DirectoryInfo(_lockDirectory)));
        TrackDirectory(_lockDirectory);
        Files = new AltinnGitRepositoryFactory(Settings);
    }

    protected static DateTimeOffset HistoryTime(int hour) => new(2026, 1, 1, hour, 0, 0, TimeSpan.Zero);

    protected AltinnRepoEditingContext CreateEmptyTestRepository()
    {
        string repoName = TestDataHelper.GenerateTestRepoName();
        _repoDir = TestDataHelper.GetTestDataRepositoryDirectory(_org, repoName, _developer);
        Directory.CreateDirectory(_repoDir);
        Repository.Init(_repoDir);
        // Independent of the machine's init.defaultBranch setting.
        File.WriteAllText(Path.Join(_repoDir, ".git", "HEAD"), $"ref: refs/heads/{General.DefaultBranch}\n");

        return AltinnRepoEditingContext.FromOrgRepoDeveloper(_org, repoName, _developer);
    }

    protected void CommitFiles(Repository repo, string author, DateTimeOffset when, params string[] relativePaths)
    {
        foreach (string relativePath in relativePaths)
        {
            string filePath = Path.Join(_repoDir, relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(filePath));
            File.WriteAllText(filePath, $"{relativePath} by {author}");
            Commands.Stage(repo, relativePath);
        }

        LibGit2Sharp.Signature signature = new(author, $"{author}@test.com", when);
        repo.Commit($"Change by {author}", signature, signature);
    }

    protected static void SetRemoteDefaultBranch(Repository repo, LibGit2Sharp.Commit commit)
    {
        repo.Refs.Add($"refs/remotes/origin/{General.DefaultBranch}", commit.Id, allowOverwrite: true);
    }

    protected AltinnAuthenticatedRepoEditingContext CreateCheckout(
        string repoName,
        out string localRepoPath,
        out string collaboratorRepoPath
    )
    {
        AltinnRepoEditingContext editingContext = AltinnRepoEditingContext.FromOrgRepoDeveloper(
            _org,
            repoName,
            _developer
        );

        localRepoPath = TestDataHelper.GetTestDataRepositoryDirectory(_org, repoName, _developer);
        string remoteRepoPath = $"{TestDataHelper.GetTestDataRemoteRepository(_org, repoName)}.git";
        collaboratorRepoPath = $"{remoteRepoPath}-collaborator";
        string seedRepoPath = $"{remoteRepoPath}-seed";

        _repoDir = localRepoPath;
        TrackDirectory(remoteRepoPath);
        TrackDirectory(collaboratorRepoPath);
        TrackDirectory(seedRepoPath);

        Directory.CreateDirectory(Path.GetDirectoryName(remoteRepoPath)!);
        Directory.CreateDirectory(Path.GetDirectoryName(localRepoPath)!);

        Repository.Init(seedRepoPath);
        using (Repository seedRepo = new(seedRepoPath))
        {
            File.WriteAllText(
                Path.Join(seedRepoPath, "test.txt"),
                """
                line one
                line two
                line three
                line four
                line five
                line six
                line seven
                line eight
                line nine
                line ten
                line eleven
                line twelve
                """
            );
            Commands.Stage(seedRepo, "test.txt");
            var signature = new LibGit2Sharp.Signature(_developer, $"{_developer}@test.com", DateTimeOffset.Now);
            seedRepo.Commit("Initial commit", signature, signature);
            UseDefaultBranch(seedRepo);
        }

        Repository.Init(remoteRepoPath, true);
        using (Repository seedRepo = new(seedRepoPath))
        {
            Remote remote = seedRepo.Network.Remotes.Add("origin", remoteRepoPath);
            seedRepo.Network.Push(remote, $"refs/heads/{General.DefaultBranch}", new PushOptions());
        }

        Repository.Clone(remoteRepoPath, localRepoPath, new CloneOptions { BranchName = General.DefaultBranch });
        Repository.Clone(remoteRepoPath, collaboratorRepoPath, new CloneOptions { BranchName = General.DefaultBranch });

        return AltinnAuthenticatedRepoEditingContext.FromEditingContext(editingContext, "dummytoken");
    }

    protected string CommitAndPushChange(
        string collaboratorRepoPath,
        string filePath,
        string content,
        string commitMessage
    )
    {
        using var collaboratorRepo = new Repository(collaboratorRepoPath);
        File.WriteAllText(Path.Join(collaboratorRepoPath, filePath), content);
        Commands.Stage(collaboratorRepo, filePath);
        var signature = new LibGit2Sharp.Signature(_developer, $"{_developer}@test.com", DateTimeOffset.Now);
        LibGit2Sharp.Commit commit = collaboratorRepo.Commit(commitMessage, signature, signature);
        collaboratorRepo.Network.Push(collaboratorRepo.Head, new PushOptions());
        return commit.Sha;
    }

    protected string CommitLocalChange(
        string repoPath,
        string filePath,
        string content,
        string commitMessage,
        string emailDomain = "test.com"
    )
    {
        using var repo = new Repository(repoPath);
        File.WriteAllText(Path.Join(repoPath, filePath), content);
        Commands.Stage(repo, filePath);
        var signature = new LibGit2Sharp.Signature(_developer, $"{_developer}@{emailDomain}", DateTimeOffset.Now);
        return repo.Commit(commitMessage, signature, signature).Sha;
    }

    protected static string GetRemotePath(string repoPath)
    {
        using Repository repo = new(repoPath);
        return new Uri(repo.Network.Remotes["origin"].Url).LocalPath;
    }

    /// <summary>
    /// Makes the remote refuse to change the branch, as Gitea does for a protected branch: the push itself completes
    /// and the refusal is in its report.
    /// </summary>
    protected static string LockRemoteBranch(string repoPath, string branchName)
    {
        string remotePath = GetRemotePath(repoPath);
        File.WriteAllText(Path.Join(remotePath, "refs", "heads", $"{branchName}.lock"), string.Empty);
        return remotePath;
    }

    protected void PushNewBranch(string repoPath, string branchName, string filePath)
    {
        using Repository repo = new(repoPath);
        Branch branch = repo.CreateBranch(branchName, repo.Branches[General.DefaultBranch].Tip);
        Commands.Checkout(repo, branch);
        CommitLocalChange(repoPath, filePath, "content", $"add {filePath}");
        repo.Network.Push(repo.Network.Remotes["origin"], $"refs/heads/{branchName}", new PushOptions());
        Commands.Checkout(repo, General.DefaultBranch);
    }

    protected static void WriteFile(string repoPath, string filePath, string content)
    {
        string fullPath = Path.Join(repoPath, filePath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath));
        File.WriteAllText(fullPath, content);
    }

    protected static void UseDefaultBranch(Repository repo)
    {
        string currentHeadBranch = repo.Head.FriendlyName;
        if (currentHeadBranch == General.DefaultBranch)
        {
            return;
        }

        Branch defaultBranch = repo.CreateBranch(General.DefaultBranch, repo.Head.Tip);
        Commands.Checkout(repo, defaultBranch);
        repo.Branches.Remove(currentHeadBranch);
    }

    protected void TrackDirectory(string directory) => _extraDirsToCleanUp.Add(directory);

    public void Dispose()
    {
        try
        {
            foreach (string directory in _extraDirsToCleanUp.Append(_repoDir))
            {
                if (!string.IsNullOrWhiteSpace(directory) && Directory.Exists(directory))
                {
                    Directory.Delete(directory, true);
                }
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Failed to clean up test directory: {ex.Message}");
        }
    }
}
