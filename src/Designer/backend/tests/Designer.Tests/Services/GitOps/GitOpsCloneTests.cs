#nullable disable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Constants;
using Altinn.Studio.Designer.Enums;
using Altinn.Studio.Designer.Exceptions.SourceControl;
using Altinn.Studio.Designer.Models;
using Altinn.Studio.Designer.Models.Checkouts;
using Altinn.Studio.Designer.Services.Implementation.Assistant;
using Altinn.Studio.Designer.Services.Implementation.Checkouts;
using Altinn.Studio.Designer.Services.Implementation.GitOps;
using Altinn.Studio.Designer.Services.Implementation.Organisation;
using Designer.Tests.Services.Checkouts;
using Designer.Tests.Utils;
using LibGit2Sharp;
using Xunit;
using DesignerRepositoryStatus = Altinn.Studio.Designer.Enums.RepositoryStatus;
using FileStatus = LibGit2Sharp.FileStatus;
using RepositoryStatus = LibGit2Sharp.RepositoryStatus;

namespace Designer.Tests.Services.GitOps;

public class GitOpsCloneTests : CheckoutTestsBase
{
    private GitOpsClone Clone => new(Remote);

    [Fact]
    public void ResetToRemote_DiscardsLocalWork_AndMatchesTheRemoteBranch()
    {
        string repoName = TestDataHelper.GenerateTestRepoName();
        AltinnAuthenticatedRepoEditingContext authenticatedContext = CreateCheckout(
            repoName,
            out string localRepoPath,
            out string collaboratorRepoPath
        );
        string remoteSha = CommitAndPushChange(collaboratorRepoPath, "remote-only.txt", "remote content", "remote");
        CommitLocalChange(localRepoPath, "local-commit.txt", "local content", "local");
        using (Repository localRepo = new(localRepoPath))
        {
            Commands.Checkout(localRepo, localRepo.CreateBranch("other"));
        }
        File.WriteAllText(Path.Join(localRepoPath, "test.txt"), "uncommitted change");
        File.WriteAllText(Path.Join(localRepoPath, "untracked.txt"), "untracked");

        Clone.ResetToRemote(authenticatedContext, localRepoPath);

        using Repository repo = new(localRepoPath);
        Assert.Equal(General.DefaultBranch, repo.Head.FriendlyName);
        Assert.Equal(remoteSha, repo.Head.Tip.Sha);
        Assert.False(repo.RetrieveStatus().IsDirty);
        Assert.True(File.Exists(Path.Join(localRepoPath, "remote-only.txt")));
        Assert.False(File.Exists(Path.Join(localRepoPath, "local-commit.txt")));
        Assert.False(File.Exists(Path.Join(localRepoPath, "untracked.txt")));
    }

    [Fact]
    public void ResetToRemote_WhenTheRemoteDeletedTheDefaultBranch_Throws()
    {
        AltinnAuthenticatedRepoEditingContext authenticatedContext = CreateCheckout(
            TestDataHelper.GenerateTestRepoName(),
            out string localRepoPath,
            out _
        );
        using (Repository remoteRepo = new(GetRemotePath(localRepoPath)))
        {
            remoteRepo.Refs.Remove($"refs/heads/{General.DefaultBranch}");
        }

        Assert.Throws<BranchNotFoundException>(() => Clone.ResetToRemote(authenticatedContext, localRepoPath));
    }

    [Fact]
    public void ResetToRemote_RemovesIgnoredFiles()
    {
        string repoName = TestDataHelper.GenerateTestRepoName();
        AltinnAuthenticatedRepoEditingContext authenticatedContext = CreateCheckout(
            repoName,
            out string localRepoPath,
            out _
        );
        WriteFile(localRepoPath, ".gitignore", "stale.yaml\nignored-folder/\n");
        WriteFile(localRepoPath, "stale.yaml", "stale manifest");
        WriteFile(localRepoPath, "ignored-folder/manifest.yaml", "stale manifest");

        Clone.ResetToRemote(authenticatedContext, localRepoPath);

        Assert.False(File.Exists(Path.Join(localRepoPath, ".gitignore")));
        Assert.False(File.Exists(Path.Join(localRepoPath, "stale.yaml")));
        Assert.False(File.Exists(Path.Join(localRepoPath, "ignored-folder", "manifest.yaml")));
        Assert.True(File.Exists(Path.Join(localRepoPath, "test.txt")));
    }

    [Fact]
    public void ResetToRemote_RemovesIgnoredFilesInAnIgnoredFolderWithTrackedFiles()
    {
        string repoName = TestDataHelper.GenerateTestRepoName();
        AltinnAuthenticatedRepoEditingContext authenticatedContext = CreateCheckout(
            repoName,
            out string localRepoPath,
            out string collaboratorRepoPath
        );
        using (Repository collaboratorRepo = new(collaboratorRepoPath))
        {
            // Tracked before the rule that ignores its folder, as staging skips ignored files.
            WriteFile(collaboratorRepoPath, "apps/tracked.yaml", "tracked manifest");
            Commands.Stage(collaboratorRepo, "apps/tracked.yaml");
            WriteFile(collaboratorRepoPath, ".gitignore", "apps/\n");
            Commands.Stage(collaboratorRepo, ".gitignore");
            var signature = new LibGit2Sharp.Signature(_developer, $"{_developer}@test.com", DateTimeOffset.Now);
            collaboratorRepo.Commit("ignore apps", signature, signature);
            collaboratorRepo.Network.Push(collaboratorRepo.Head, new PushOptions());
        }
        Clone.ResetToRemote(authenticatedContext, localRepoPath);
        WriteFile(localRepoPath, "apps/stale.yaml", "stale manifest");

        Clone.ResetToRemote(authenticatedContext, localRepoPath);

        Assert.False(File.Exists(Path.Join(localRepoPath, "apps", "stale.yaml")));
        Assert.True(File.Exists(Path.Join(localRepoPath, "apps", "tracked.yaml")));
    }

    [Fact]
    public void ResetToRemote_ThenCommitAndPush_BuildsOnTheRemoteTipWithOnlyTheNewChange()
    {
        string repoName = TestDataHelper.GenerateTestRepoName();
        AltinnAuthenticatedRepoEditingContext authenticatedContext = CreateCheckout(
            repoName,
            out string localRepoPath,
            out string collaboratorRepoPath
        );
        CommitLocalChange(localRepoPath, "failed-push.txt", "never pushed", "failed push");
        WriteFile(localRepoPath, "leftover.txt", "leftover");
        string remoteSha = CommitAndPushChange(collaboratorRepoPath, "remote-only.txt", "remote content", "remote");

        Clone.ResetToRemote(authenticatedContext, localRepoPath);
        WriteFile(localRepoPath, "new.txt", "new content");
        Clone.CommitAndPush(authenticatedContext, localRepoPath, "deploy");

        using Repository remoteRepo = new($"{TestDataHelper.GetTestDataRemoteRepository(_org, repoName)}.git");
        LibGit2Sharp.Commit pushed = remoteRepo.Branches[General.DefaultBranch].Tip;
        Assert.Equal(remoteSha, Assert.Single(pushed.Parents).Sha);
        Assert.Equal(
            ["new.txt", "remote-only.txt", "test.txt"],
            pushed.Tree.Select(entry => entry.Path).Order().ToArray()
        );
    }

    [Fact]
    public void ResetToRemote_WhenTheCloneTracksAnotherServer_FetchesFromTheConfiguredRemote()
    {
        string repoName = TestDataHelper.GenerateTestRepoName();
        AltinnAuthenticatedRepoEditingContext authenticatedContext = CreateCheckout(
            repoName,
            out string localRepoPath,
            out string otherServerRepoPath
        );
        string remoteSha;
        using (Repository localRepo = new(localRepoPath))
        {
            remoteSha = localRepo.Head.Tip.Sha;
            localRepo.Network.Remotes.Update(
                "origin",
                r =>
                {
                    r.Url = otherServerRepoPath;
                    r.PushUrl = otherServerRepoPath;
                }
            );
        }
        CommitLocalChange(otherServerRepoPath, "other-server-only.txt", "other server content", "other server");

        Clone.ResetToRemote(authenticatedContext, localRepoPath);

        using Repository repo = new(localRepoPath);
        Assert.Equal(remoteSha, repo.Head.Tip.Sha);
        Assert.False(File.Exists(Path.Join(localRepoPath, "other-server-only.txt")));
        string expectedUrl = Settings.RepositoryBaseURL + $"{_org}/{repoName}.git";
        Assert.Equal(expectedUrl, repo.Network.Remotes["origin"].Url);
        Assert.Equal(expectedUrl, repo.Network.Remotes["origin"].PushUrl);
    }
}
