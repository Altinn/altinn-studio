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
using Altinn.Studio.Designer.Enums;
using Altinn.Studio.Designer.Exceptions.SourceControl;
using Altinn.Studio.Designer.Factories;
using Altinn.Studio.Designer.Infrastructure.GitRepository;
using Altinn.Studio.Designer.Models;
using Altinn.Studio.Designer.Models.Checkouts;
using Altinn.Studio.Designer.Services.Implementation.Assistant;
using Altinn.Studio.Designer.Services.Implementation.Checkouts;
using Altinn.Studio.Designer.Services.Implementation.GitOps;
using Altinn.Studio.Designer.Services.Implementation.Organisation;
using Altinn.Studio.Designer.Services.Interfaces.Checkouts;
using Designer.Tests.Utils;
using LibGit2Sharp;
using Xunit;
using DesignerRepositoryStatus = Altinn.Studio.Designer.Enums.RepositoryStatus;
using FileStatus = LibGit2Sharp.FileStatus;
using RepositoryStatus = LibGit2Sharp.RepositoryStatus;

namespace Designer.Tests.Services.Checkouts;

public class RepoCheckoutTests : CheckoutTestsBase
{
    private RepoCheckout Checkout => new(Git, Locks, Files);

    [Fact]
    public async Task Share_AfterAssistantChanges_NamesTheAssistantAsCoAuthorOnce()
    {
        AltinnAuthenticatedRepoEditingContext authenticatedContext = CreateCheckout(
            TestDataHelper.GenerateTestRepoName(),
            out string localRepoPath,
            out _
        );
        WriteFile(localRepoPath, "App/config/texts/resource.en.json", "{}");
        AssistantAttribution.Mark(Path.Join(localRepoPath, ".git"));

        await Checkout.Share(authenticatedContext, "Del");
        WriteFile(localRepoPath, "App/config/texts/resource.nn.json", "{}");
        await Checkout.Share(authenticatedContext, "Del igjen");

        using Repository repo = new(localRepoPath);
        Assert.Equal("Del igjen", repo.Head.Tip.Message.TrimEnd());
        Assert.Equal($"Del\n\n{AssistantAttribution.Trailer}", repo.Head.Tip.Parents.Single().Message.TrimEnd());
    }

    [Fact]
    public async Task DiscardChanges_ReturnsToTheLastCommit_AndForgetsTheAssistantChanges()
    {
        AltinnAuthenticatedRepoEditingContext context = CreateCheckout(
            TestDataHelper.GenerateTestRepoName(),
            out string localRepoPath,
            out _
        );
        string committedContent = File.ReadAllText(Path.Join(localRepoPath, "test.txt"));
        WriteFile(localRepoPath, "test.txt", "changed");
        WriteFile(localRepoPath, "new.txt", "new");
        AssistantAttribution.Mark(Path.Join(localRepoPath, ".git"));

        RepoStatus status = await Checkout.DiscardChanges(context);

        Assert.Empty(status.ContentStatus);
        Assert.Equal(committedContent, File.ReadAllText(Path.Join(localRepoPath, "test.txt")));
        Assert.False(File.Exists(Path.Join(localRepoPath, "new.txt")));
        Assert.False(AssistantAttribution.IsMarked(Path.Join(localRepoPath, ".git")));
    }

    [Fact]
    public async Task Diff_ReturnsOnlyTheUncommittedChanges()
    {
        AltinnAuthenticatedRepoEditingContext context = CreateCheckout(
            TestDataHelper.GenerateTestRepoName(),
            out string localRepoPath,
            out _
        );
        CommitLocalChange(localRepoPath, "committed.txt", "content", "local update");
        WriteFile(localRepoPath, "uncommitted.txt", "new content");

        Dictionary<string, string> diff = await Checkout.Diff(context);

        Assert.Contains("+new content", Assert.Single(diff).Value);
        Assert.Contains("uncommitted.txt", diff.Keys);
    }

    [Fact]
    public async Task Diff_WithoutChanges_IsEmpty()
    {
        AltinnAuthenticatedRepoEditingContext context = CreateCheckout(
            TestDataHelper.GenerateTestRepoName(),
            out _,
            out _
        );

        Assert.Empty(await Checkout.Diff(context));
    }

    [Fact]
    public async Task Pull_DirtyAndOnlyBehind_FastForwardsWithoutLosingLocalChanges()
    {
        string repoName = TestDataHelper.GenerateTestRepoName();
        AltinnAuthenticatedRepoEditingContext authenticatedContext = CreateCheckout(
            repoName,
            out string localRepoPath,
            out string collaboratorRepoPath
        );

        CommitAndPushChange(collaboratorRepoPath, "remote-only.txt", "remote content", "remote update");
        File.WriteAllText(Path.Join(localRepoPath, "local-only.txt"), "local dirty content");

        RepoStatus status = await Checkout.Pull(authenticatedContext);

        Assert.Equal(DesignerRepositoryStatus.Ok, status.RepositoryStatus);
        using Repository localRepo = new(localRepoPath);
        Assert.True(localRepo.RetrieveStatus(new StatusOptions()).IsDirty);
        Assert.Empty(localRepo.Index.Conflicts);
        Assert.True(File.Exists(Path.Join(localRepoPath, "remote-only.txt")));
        Assert.Equal("local dirty content", File.ReadAllText(Path.Join(localRepoPath, "local-only.txt")));
    }

    [Fact]
    public async Task Pull_DirtyAndOnlyBehind_ReturnsCheckoutConflictWhenFastForwardWouldOverwrite()
    {
        string repoName = TestDataHelper.GenerateTestRepoName();
        AltinnAuthenticatedRepoEditingContext authenticatedContext = CreateCheckout(
            repoName,
            out string localRepoPath,
            out string collaboratorRepoPath
        );

        using Repository repoBeforePull = new(localRepoPath);
        string headBeforePull = repoBeforePull.Head.Tip.Sha;

        CommitAndPushChange(
            collaboratorRepoPath,
            "test.txt",
            """
            line one
            remote line two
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
            """,
            "remote conflicting update"
        );
        File.WriteAllText(
            Path.Join(localRepoPath, "test.txt"),
            """
            line one
            local line two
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

        RepoStatus status = await Checkout.Pull(authenticatedContext);

        Assert.Equal(DesignerRepositoryStatus.CheckoutConflict, status.RepositoryStatus);
        using Repository localRepo = new(localRepoPath);
        Assert.Equal(headBeforePull, localRepo.Head.Tip.Sha);
        Assert.True(localRepo.RetrieveStatus(new StatusOptions()).IsDirty);
        Assert.Empty(localRepo.Index.Conflicts);
        string fileContent = File.ReadAllText(Path.Join(localRepoPath, "test.txt"));
        Assert.Contains("local line two", fileContent);
        Assert.DoesNotContain("remote line two", fileContent);
    }

    [Fact]
    public async Task Pull_DirtyAndDiverged_ReturnsCheckoutConflictWithoutChangingAnything()
    {
        string repoName = TestDataHelper.GenerateTestRepoName();
        AltinnAuthenticatedRepoEditingContext authenticatedContext = CreateCheckout(
            repoName,
            out string localRepoPath,
            out string collaboratorRepoPath
        );
        string headBeforePull;

        using (Repository localRepo = new(localRepoPath))
        {
            File.WriteAllText(Path.Join(localRepoPath, "test.txt"), "local committed change");
            Commands.Stage(localRepo, "test.txt");
            var signature = new LibGit2Sharp.Signature(_developer, $"{_developer}@test.com", DateTimeOffset.Now);
            localRepo.Commit("local committed update", signature, signature);
            headBeforePull = localRepo.Head.Tip.Sha;
        }

        CommitAndPushChange(collaboratorRepoPath, "remote-only.txt", "remote content", "remote update");
        File.WriteAllText(Path.Join(localRepoPath, "local-only.txt"), "dirty change");

        RepoStatus status = await Checkout.Pull(authenticatedContext);

        Assert.Equal(DesignerRepositoryStatus.CheckoutConflict, status.RepositoryStatus);
        using Repository localRepoAfterPull = new(localRepoPath);
        Assert.Equal(headBeforePull, localRepoAfterPull.Head.Tip.Sha);
        Assert.False(File.Exists(Path.Join(localRepoPath, "remote-only.txt")));
        Assert.Equal("dirty change", File.ReadAllText(Path.Join(localRepoPath, "local-only.txt")));
    }

    [Fact]
    public async Task Pull_CleanAndDiverged_CombinesWithoutMergeCommit()
    {
        string repoName = TestDataHelper.GenerateTestRepoName();
        AltinnAuthenticatedRepoEditingContext authenticatedContext = CreateCheckout(
            repoName,
            out string localRepoPath,
            out string collaboratorRepoPath
        );
        string localCommitSha;

        using (Repository localRepo = new(localRepoPath))
        {
            File.WriteAllText(
                Path.Join(localRepoPath, "test.txt"),
                """
                line one
                local line two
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
            Commands.Stage(localRepo, "test.txt");
            var signature = new LibGit2Sharp.Signature(_developer, $"{_developer}@test.com", DateTimeOffset.Now);
            localCommitSha = localRepo.Commit("local committed update", signature, signature).Sha;
        }

        string remoteCommitSha = CommitAndPushChange(
            collaboratorRepoPath,
            "remote-only.txt",
            "remote content",
            "remote update"
        );

        RepoStatus status = await Checkout.Pull(authenticatedContext);

        Assert.Equal(DesignerRepositoryStatus.Ok, status.RepositoryStatus);
        using Repository localRepoAfterPull = new(localRepoPath);
        Assert.NotEqual(localCommitSha, localRepoAfterPull.Head.Tip.Sha);
        Assert.Single(localRepoAfterPull.Head.Tip.Parents);
        Assert.Equal(remoteCommitSha, localRepoAfterPull.Head.Tip.Parents.Single().Sha);
    }

    [Fact]
    public async Task Pull_CleanAndDivergedWithConflicts_LeavesConflictsInWorkingDirectory()
    {
        string repoName = TestDataHelper.GenerateTestRepoName();
        AltinnAuthenticatedRepoEditingContext authenticatedContext = CreateCheckout(
            repoName,
            out string localRepoPath,
            out string collaboratorRepoPath
        );
        string localCommitSha;

        using (Repository localRepo = new(localRepoPath))
        {
            File.WriteAllText(
                Path.Join(localRepoPath, "test.txt"),
                """
                line one
                local line two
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
            Commands.Stage(localRepo, "test.txt");
            var signature = new LibGit2Sharp.Signature(_developer, $"{_developer}@test.com", DateTimeOffset.Now);
            localCommitSha = localRepo.Commit("local committed update", signature, signature).Sha;
        }

        CommitAndPushChange(
            collaboratorRepoPath,
            "test.txt",
            """
            line one
            remote line two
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
            """,
            "remote conflicting update"
        );

        RepoStatus status = await Checkout.Pull(authenticatedContext);

        Assert.Equal(DesignerRepositoryStatus.MergeConflict, status.RepositoryStatus);
        using (Repository localRepoAfterPull = new(localRepoPath))
        {
            Assert.Equal(localCommitSha, localRepoAfterPull.Head.Tip.Sha);
            Assert.Equal(CurrentOperation.Merge, localRepoAfterPull.Info.CurrentOperation);
            Assert.Equal("test.txt", Assert.Single(localRepoAfterPull.Index.Conflicts).Ours.Path);
        }
        string fileContent = File.ReadAllText(Path.Join(localRepoPath, "test.txt"));
        Assert.Contains("local line two", fileContent);
        Assert.Contains("remote line two", fileContent);

        Assert.Equal(DesignerRepositoryStatus.MergeConflict, Git.Status(authenticatedContext).RepositoryStatus);
        Assert.Equal(
            DesignerRepositoryStatus.MergeConflict,
            (await Checkout.Pull(authenticatedContext)).RepositoryStatus
        );
    }

    [Fact]
    public async Task Pull_CleanAndDivergedWithLocalStudioCommit_KeepsTheStudioAuthor()
    {
        string repoName = TestDataHelper.GenerateTestRepoName();
        AltinnAuthenticatedRepoEditingContext authenticatedContext = CreateCheckout(
            repoName,
            out string localRepoPath,
            out string collaboratorRepoPath
        );

        string localCommitSha = CommitLocalChange(
            localRepoPath,
            "local-only.txt",
            "local content",
            "local studio update",
            General.StudioCommitEmailDomain
        );
        CommitAndPushChange(collaboratorRepoPath, "remote-only.txt", "remote content", "remote update");

        RepoStatus status = await Checkout.Pull(authenticatedContext);

        Assert.Equal(DesignerRepositoryStatus.Ok, status.RepositoryStatus);
        using Repository localRepoAfterPull = new(localRepoPath);
        Assert.NotEqual(localCommitSha, localRepoAfterPull.Head.Tip.Sha);
        Assert.Equal("local studio update", localRepoAfterPull.Head.Tip.MessageShort);
        Assert.Equal($"{_developer}@{General.StudioCommitEmailDomain}", localRepoAfterPull.Head.Tip.Author.Email);
    }

    [Fact]
    public async Task Pull_WhenALockStopsTheBranchMove_SharingCombinesAgain()
    {
        string repoName = TestDataHelper.GenerateTestRepoName();
        AltinnAuthenticatedRepoEditingContext authenticatedContext = CreateCheckout(
            repoName,
            out string localRepoPath,
            out string collaboratorRepoPath
        );
        string remoteContent = File.ReadAllText(Path.Join(localRepoPath, "test.txt"))
            .Replace("line two", "remote line two");
        string remoteTipSha = CommitAndPushChange(collaboratorRepoPath, "test.txt", remoteContent, "remote update");
        string localCommitSha = CommitLocalChange(localRepoPath, "local-only.txt", "local content", "local update");
        string lockPath = Path.Join(localRepoPath, ".git", "refs", "heads", "master.lock");
        File.WriteAllText(lockPath, string.Empty);

        await Assert.ThrowsAnyAsync<LibGit2SharpException>(() => Checkout.Pull(authenticatedContext));

        // The merge has ended, and its files are left as uncommitted changes.
        File.Delete(lockPath);
        using (Repository localRepo = new(localRepoPath))
        {
            Assert.Equal(localCommitSha, localRepo.Head.Tip.Sha);
            Assert.Equal(CurrentOperation.None, localRepo.Info.CurrentOperation);
            Assert.True(localRepo.RetrieveStatus(new StatusOptions()).IsDirty);
        }

        Assert.IsType<ShareResult.Shared>(await Checkout.Share(authenticatedContext, "share"));

        using Repository sharedRepo = new(localRepoPath);
        Assert.Equal(remoteTipSha, Assert.Single(sharedRepo.Head.Tip.Parents).Sha);
        Assert.Equal(CurrentOperation.None, sharedRepo.Info.CurrentOperation);
        Assert.False(sharedRepo.RetrieveStatus(new StatusOptions()).IsDirty);
        Assert.Equal(remoteContent, File.ReadAllText(Path.Join(localRepoPath, "test.txt")));
        Assert.True(File.Exists(Path.Join(localRepoPath, "local-only.txt")));
    }

    [Fact]
    public void Combine_WhenAnUncommittedFolderReplacesAChangedFile_KeepsTheFolder()
    {
        string repoName = TestDataHelper.GenerateTestRepoName();
        AltinnAuthenticatedRepoEditingContext authenticatedContext = CreateCheckout(
            repoName,
            out string localRepoPath,
            out string collaboratorRepoPath
        );
        string remoteContent = File.ReadAllText(Path.Join(localRepoPath, "test.txt"))
            .Replace("line two", "remote line two");
        CommitAndPushChange(collaboratorRepoPath, "test.txt", remoteContent, "remote update");
        string localCommitSha = CommitLocalChange(localRepoPath, "local-only.txt", "local content", "local update");
        File.Delete(Path.Join(localRepoPath, "test.txt"));
        WriteFile(localRepoPath, "test.txt/user.txt", "user content");

        Assert.Throws<CheckoutConflictException>(() => Combine(localRepoPath, authenticatedContext));

        using Repository localRepo = new(localRepoPath);
        Assert.Equal(localCommitSha, localRepo.Head.Tip.Sha);
        Assert.Equal("user content", File.ReadAllText(Path.Join(localRepoPath, "test.txt", "user.txt")));
    }

    [Fact]
    public void Combine_WithAnUncommittedFileOutOfTheWay_KeepsItUncommitted()
    {
        string repoName = TestDataHelper.GenerateTestRepoName();
        AltinnAuthenticatedRepoEditingContext authenticatedContext = CreateCheckout(
            repoName,
            out string localRepoPath,
            out string collaboratorRepoPath
        );
        string remoteTipSha = CommitAndPushChange(
            collaboratorRepoPath,
            "remote-only.txt",
            "remote content",
            "remote update"
        );
        CommitLocalChange(localRepoPath, "local-only.txt", "local content", "local update");
        string uncommittedContent = File.ReadAllText(Path.Join(localRepoPath, "test.txt"))
            .Replace("line two", "uncommitted line two");
        File.WriteAllText(Path.Join(localRepoPath, "test.txt"), uncommittedContent);
        WriteFile(localRepoPath, "untracked.txt", "untracked content");

        CheckoutGit.CombineResult result = Combine(localRepoPath, authenticatedContext);

        Assert.IsType<CheckoutGit.CombineResult.Combined>(result);
        using Repository localRepo = new(localRepoPath);
        Assert.Equal(remoteTipSha, Assert.Single(localRepo.Head.Tip.Parents).Sha);
        Assert.Equal(CurrentOperation.None, localRepo.Info.CurrentOperation);
        Assert.Empty(Directory.GetFiles(localRepo.Info.Path, "MERGE_*"));
        Assert.NotNull(localRepo.Head.Tip["local-only.txt"]);
        Assert.NotNull(localRepo.Head.Tip["remote-only.txt"]);
        Assert.Null(localRepo.Head.Tip["untracked.txt"]);
        RepositoryStatus repositoryStatus = localRepo.RetrieveStatus(new StatusOptions());
        Assert.Equal(FileStatus.ModifiedInWorkdir, repositoryStatus["test.txt"].State);
        Assert.Equal(FileStatus.NewInWorkdir, repositoryStatus["untracked.txt"].State);
        Assert.Equal(uncommittedContent, File.ReadAllText(Path.Join(localRepoPath, "test.txt")));
    }

    [Fact]
    public async Task Pull_WithALocalCommitMessageThatIsNotUtf8_MergesAndKeepsTheCommit()
    {
        string repoName = TestDataHelper.GenerateTestRepoName();
        AltinnAuthenticatedRepoEditingContext authenticatedContext = CreateCheckout(
            repoName,
            out string localRepoPath,
            out string collaboratorRepoPath
        );
        CommitAndPushChange(collaboratorRepoPath, "remote-only.txt", "remote content", "remote update");
        string localCommitSha;
        using (Repository localRepo = new(localRepoPath))
        {
            // Such a commit can come from Gitea, and becomes local when someone rewrites the branch there.
            LibGit2Sharp.Commit head = localRepo.Head.Tip;
            string headers =
                $"tree {head.Tree.Sha}\nparent {head.Sha}\n"
                + "author someone <someone@test.com> 1700000000 +0100\n"
                + "committer someone <someone@test.com> 1700000000 +0100\nencoding ISO-8859-1\n\n";
            byte[] data = [.. Encoding.ASCII.GetBytes(headers), .. Encoding.Latin1.GetBytes("Blåbær og øl\n")];
            ObjectId commitId = localRepo.ObjectDatabase.Write<LibGit2Sharp.Commit>(data);
            localRepo.Refs.UpdateTarget(localRepo.Refs[$"refs/heads/{General.DefaultBranch}"], commitId);
            localCommitSha = commitId.Sha;
        }

        RepoStatus status = await Checkout.Pull(authenticatedContext);

        Assert.Equal(DesignerRepositoryStatus.Ok, status.RepositoryStatus);
        using Repository pulledRepo = new(localRepoPath);
        Assert.Contains(localCommitSha, pulledRepo.Head.Tip.Parents.Select(parent => parent.Sha));
        Assert.Equal(CurrentOperation.None, pulledRepo.Info.CurrentOperation);
        Assert.True(File.Exists(Path.Join(localRepoPath, "remote-only.txt")));
    }

    [Fact]
    public void Combine_WithSeveralLocalCommits_CombinesThemOnTopOfTheRemoteBranch()
    {
        string repoName = TestDataHelper.GenerateTestRepoName();
        AltinnAuthenticatedRepoEditingContext authenticatedContext = CreateCheckout(
            repoName,
            out string localRepoPath,
            out string collaboratorRepoPath
        );
        string remoteCommitSha = CommitAndPushChange(
            collaboratorRepoPath,
            "remote-only.txt",
            "remote content",
            "remote update"
        );
        CommitLocalChange(localRepoPath, "first.txt", "first", "first local update");
        CommitLocalChange(localRepoPath, "second.txt", "second", "second local update");

        CheckoutGit.CombineResult result = Combine(localRepoPath, authenticatedContext);

        Assert.IsType<CheckoutGit.CombineResult.Combined>(result);
        using Repository localRepo = new(localRepoPath);
        Assert.Equal(remoteCommitSha, Assert.Single(localRepo.Head.Tip.Parents).Sha);
        Assert.Equal("first local update\n\nsecond local update\n", localRepo.Head.Tip.Message);
        Assert.True(File.Exists(Path.Join(localRepoPath, "first.txt")));
        Assert.True(File.Exists(Path.Join(localRepoPath, "second.txt")));
        Assert.True(File.Exists(Path.Join(localRepoPath, "remote-only.txt")));
    }

    [Fact]
    public async Task Share_WhenAheadWithNothingUncommitted_PushesTheCommits()
    {
        string repoName = TestDataHelper.GenerateTestRepoName();
        AltinnAuthenticatedRepoEditingContext authenticatedContext = CreateCheckout(
            repoName,
            out string localRepoPath,
            out string collaboratorRepoPath
        );
        string localCommitSha = CommitLocalChange(localRepoPath, "local-only.txt", "local content", "local update");

        await Checkout.Share(authenticatedContext, "share");

        using Repository collaboratorRepo = new(collaboratorRepoPath);
        Commands.Fetch(collaboratorRepo, "origin", [], new FetchOptions(), null);
        Assert.Equal(localCommitSha, collaboratorRepo.Branches[$"origin/{General.DefaultBranch}"].Tip.Sha);
    }

    [Fact]
    public async Task Share_WhenGiteaRefusesThePush_KeepsTheCommitForTheNextShare()
    {
        AltinnAuthenticatedRepoEditingContext authenticatedContext = CreateCheckout(
            TestDataHelper.GenerateTestRepoName(),
            out string localRepoPath,
            out _
        );
        string remotePath = LockRemoteBranch(localRepoPath, General.DefaultBranch);
        File.WriteAllText(Path.Join(localRepoPath, "local.txt"), "local change");

        Assert.IsType<ShareResult.Rejected>(await Checkout.Share(authenticatedContext, "change"));

        // The commit stays, and the next share pushes it.
        File.Delete(Path.Join(remotePath, "refs", "heads", $"{General.DefaultBranch}.lock"));
        await Checkout.Share(authenticatedContext, "retry");
        using Repository remoteRepo = new(remotePath);
        Assert.Equal("change", remoteRepo.Branches[General.DefaultBranch].Tip.MessageShort);
    }

    [Fact]
    public async Task DeleteBranch_WhenTheRemoteRefuses_Throws()
    {
        AltinnAuthenticatedRepoEditingContext authenticatedContext = CreateCheckout(
            TestDataHelper.GenerateTestRepoName(),
            out string localRepoPath,
            out string collaboratorRepoPath
        );
        PushNewBranch(collaboratorRepoPath, "feature", "feature.txt");
        LockRemoteBranch(localRepoPath, "feature");

        await Assert.ThrowsAsync<PushRefusedException>(() => Checkout.DeleteBranch(authenticatedContext, "feature"));
    }

    [Fact]
    public async Task DeleteBranch_WhenTheBranchIsAlreadyDeletedOnTheRemote_DoesNothing()
    {
        AltinnAuthenticatedRepoEditingContext authenticatedContext = CreateCheckout(
            TestDataHelper.GenerateTestRepoName(),
            out string localRepoPath,
            out string collaboratorRepoPath
        );
        PushNewBranch(collaboratorRepoPath, "feature", "feature.txt");
        Git.Fetch(authenticatedContext);
        using (Repository remoteRepo = new(GetRemotePath(localRepoPath)))
        {
            remoteRepo.Branches.Remove("feature");
        }

        await Checkout.DeleteBranch(authenticatedContext, "feature");

        using Repository localRepo = new(localRepoPath);
        Assert.Null(localRepo.Branches["origin/feature"]);
    }

    [Fact]
    public async Task SwitchBranch_WhenAnotherRemoteBranchEndsInTheSameName_ChecksOutTheRightOne()
    {
        AltinnAuthenticatedRepoEditingContext authenticatedContext = CreateCheckout(
            TestDataHelper.GenerateTestRepoName(),
            out string localRepoPath,
            out string collaboratorRepoPath
        );
        PushNewBranch(collaboratorRepoPath, "develop/test", "develop-test.txt");
        PushNewBranch(collaboratorRepoPath, "test", "test-branch.txt");

        RepoStatus status = await SwitchTo(authenticatedContext, "test");

        Assert.Equal("test", status.CurrentBranch);
        Assert.True(File.Exists(Path.Join(localRepoPath, "test-branch.txt")));
        Assert.False(File.Exists(Path.Join(localRepoPath, "develop-test.txt")));
        using Repository localRepo = new(localRepoPath);
        Assert.Equal("refs/remotes/origin/test", localRepo.Head.TrackedBranch.CanonicalName);
    }

    [Fact]
    public async Task SwitchBranch_WithAnIgnoredFile_ChecksOutTheBranch()
    {
        AltinnAuthenticatedRepoEditingContext authenticatedContext = CreateCheckout(
            TestDataHelper.GenerateTestRepoName(),
            out string localRepoPath,
            out string collaboratorRepoPath
        );
        CommitAndPushChange(collaboratorRepoPath, ".gitignore", "*.log\n", "ignore logs");
        PushNewBranch(collaboratorRepoPath, "feature", "feature.txt");
        await Checkout.Pull(authenticatedContext);
        File.WriteAllText(Path.Join(localRepoPath, "app.log"), "ignored");

        RepoStatus status = await SwitchTo(authenticatedContext, "feature");

        Assert.Equal("feature", status.CurrentBranch);
        Assert.True(File.Exists(Path.Join(localRepoPath, "app.log")));
    }

    [Fact]
    public async Task SwitchBranch_WithUncommittedChanges_StaysOnTheBranch()
    {
        AltinnAuthenticatedRepoEditingContext authenticatedContext = CreateCheckout(
            TestDataHelper.GenerateTestRepoName(),
            out string localRepoPath,
            out string collaboratorRepoPath
        );
        PushNewBranch(collaboratorRepoPath, "feature", "feature.txt");
        File.WriteAllText(Path.Join(localRepoPath, "local.txt"), "local change");

        SwitchResult result = await Checkout.SwitchBranch(authenticatedContext, "feature");

        var blocked = Assert.IsType<SwitchResult.UncommittedChanges>(result);
        Assert.Equal("local.txt", Assert.Single(blocked.Files).FilePath);
        Assert.Equal(General.DefaultBranch, blocked.CurrentBranch);
        Assert.Equal(General.DefaultBranch, Checkout.CurrentBranch(authenticatedContext).BranchName);
    }

    [Fact]
    public async Task SwitchBranch_ToABranchThatDoesNotExist_Throws()
    {
        AltinnAuthenticatedRepoEditingContext context = CreateCheckout(
            TestDataHelper.GenerateTestRepoName(),
            out _,
            out _
        );

        await Assert.ThrowsAsync<InvalidOperationException>(() => Checkout.SwitchBranch(context, "missing"));
    }

    private async Task<RepoStatus> SwitchTo(AltinnAuthenticatedRepoEditingContext context, string branchName) =>
        Assert.IsType<SwitchResult.Switched>(await Checkout.SwitchBranch(context, branchName)).Status;

    [Fact]
    public async Task DeleteBranch_DeletesItInGiteaAndInTheCheckout()
    {
        AltinnAuthenticatedRepoEditingContext context = CreateCheckout(
            TestDataHelper.GenerateTestRepoName(),
            out string localRepoPath,
            out string collaboratorRepoPath
        );
        PushNewBranch(collaboratorRepoPath, "feature", "feature.txt");
        await SwitchTo(context, "feature");
        await SwitchTo(context, General.DefaultBranch);

        Assert.Equal(DeleteBranchResult.Success, await Checkout.DeleteBranch(context, "feature"));

        using Repository localRepo = new(localRepoPath);
        Assert.Equal([General.DefaultBranch], localRepo.Branches.Where(b => !b.IsRemote).Select(b => b.FriendlyName));
        using Repository remoteRepo = new(GetRemotePath(localRepoPath));
        Assert.Null(remoteRepo.Branches["feature"]);
    }

    [Fact]
    public async Task DeleteBranch_ForTheDefaultBranchAndTheCheckedOutOne_DeletesNothing()
    {
        AltinnAuthenticatedRepoEditingContext context = CreateCheckout(
            TestDataHelper.GenerateTestRepoName(),
            out string localRepoPath,
            out string collaboratorRepoPath
        );
        PushNewBranch(collaboratorRepoPath, "feature", "feature.txt");
        await SwitchTo(context, "feature");

        Assert.Equal(
            DeleteBranchResult.DefaultBranchProtected,
            await Checkout.DeleteBranch(context, General.DefaultBranch)
        );
        Assert.Equal(DeleteBranchResult.CheckedOutBranchProtected, await Checkout.DeleteBranch(context, "feature"));

        using Repository remoteRepo = new(GetRemotePath(localRepoPath));
        Assert.Equal(2, remoteRepo.Branches.Count());
    }

    [Fact]
    public async Task Share_WhenSomeoneElsePushedFirst_PutsTheChangesOnTopAndReportsTheirFiles()
    {
        AltinnAuthenticatedRepoEditingContext context = CreateCheckout(
            TestDataHelper.GenerateTestRepoName(),
            out string localRepoPath,
            out string collaboratorRepoPath
        );
        string theirCommit = CommitAndPushChange(collaboratorRepoPath, "theirs.txt", "theirs", "their change");
        WriteFile(localRepoPath, "mine.txt", "mine");

        ShareResult result = await Checkout.Share(context, "my change");

        Assert.Equal(["theirs.txt"], Assert.IsType<ShareResult.Shared>(result).IncomingFiles);
        using Repository remoteRepo = new(GetRemotePath(localRepoPath));
        LibGit2Sharp.Commit tip = remoteRepo.Branches[General.DefaultBranch].Tip;
        Assert.Equal("my change", tip.MessageShort);
        Assert.Equal(theirCommit, Assert.Single(tip.Parents).Sha);
        Assert.Empty((await Checkout.Status(context)).ContentStatus);
    }

    [Fact]
    public async Task Share_WhenSomeoneElseChangedTheSameLines_LeavesTheConflictInTheFiles()
    {
        AltinnAuthenticatedRepoEditingContext context = CreateCheckout(
            TestDataHelper.GenerateTestRepoName(),
            out string localRepoPath,
            out string collaboratorRepoPath
        );
        string theirCommit = CommitAndPushChange(collaboratorRepoPath, "test.txt", "theirs", "their change");
        WriteFile(localRepoPath, "test.txt", "mine");

        ShareResult result = await Checkout.Share(context, "my change");

        Assert.Equal(["test.txt"], Assert.IsType<ShareResult.Conflict>(result).Files);
        string content = File.ReadAllText(Path.Join(localRepoPath, "test.txt"));
        Assert.Contains("mine", content);
        Assert.Contains("theirs", content);
        Assert.True((await Checkout.Status(context)).HasMergeConflict);
        using Repository remoteRepo = new(GetRemotePath(localRepoPath));
        Assert.Equal(theirCommit, remoteRepo.Branches[General.DefaultBranch].Tip.Sha);
    }

    [Fact]
    public async Task Share_WithoutChanges_HasNothingToShare()
    {
        AltinnAuthenticatedRepoEditingContext context = CreateCheckout(
            TestDataHelper.GenerateTestRepoName(),
            out _,
            out _
        );

        Assert.IsType<ShareResult.NothingToShare>(await Checkout.Share(context, "nothing"));
    }

    [Fact]
    public async Task Status_WithoutACheckout_ClonesTheRepository()
    {
        AltinnAuthenticatedRepoEditingContext context = CreateCheckout(
            TestDataHelper.GenerateTestRepoName(),
            out string localRepoPath,
            out _
        );
        Directory.Delete(localRepoPath, true);

        RepoStatus status = await Checkout.Status(context);

        Assert.Equal(General.DefaultBranch, status.CurrentBranch);
        Assert.True(File.Exists(Path.Join(localRepoPath, "test.txt")));
    }

    [Fact]
    public async Task Status_WithoutACheckoutOrARepositoryInGitea_ReportsThatThereIsNoCheckout()
    {
        var context = AltinnAuthenticatedRepoEditingContext.FromOrgRepoDeveloperToken(
            _org,
            TestDataHelper.GenerateTestRepoName(),
            _developer,
            "dummytoken"
        );

        await Assert.ThrowsAsync<RepositoryNotFoundException>(() => Checkout.Status(context));
    }

    [Fact]
    public async Task Reset_ReplacesTheCheckoutWithANewClone()
    {
        AltinnAuthenticatedRepoEditingContext context = CreateCheckout(
            TestDataHelper.GenerateTestRepoName(),
            out string localRepoPath,
            out _
        );
        CommitLocalChange(localRepoPath, "committed.txt", "content", "never shared");
        WriteFile(localRepoPath, "uncommitted.txt", "content");

        await Checkout.Reset(context);

        RepoStatus status = await Checkout.Status(context);
        Assert.Empty(status.ContentStatus);
        Assert.Equal(0, status.AheadBy);
        Assert.False(File.Exists(Path.Join(localRepoPath, "committed.txt")));
    }

    [Fact]
    public async Task ResetTo_GivesTheFilesOfTheSource_AndSharesThemToTheTarget()
    {
        AltinnAuthenticatedRepoEditingContext source = CreateCheckout(
            TestDataHelper.GenerateTestRepoName(),
            out string sourcePath,
            out _
        );
        AltinnAuthenticatedRepoEditingContext target = CreateCheckoutOfEmptyRepository(out string targetPath);

        await Checkout.ResetTo(target, source);
        WriteFile(targetPath, "new.txt", "new");
        ShareResult result = await Checkout.Share(target, "App cloned");

        Assert.IsType<ShareResult.Shared>(result);
        using Repository remoteRepo = new(GetRemotePath(targetPath));
        Assert.EndsWith($"{target.Repo}.git/", remoteRepo.Info.Path);
        Assert.Equal(["new.txt", "test.txt"], remoteRepo.Head.Tip.Tree.Select(entry => entry.Path).Order());
        using Repository sourceRemoteRepo = new(GetRemotePath(sourcePath));
        Assert.Equal("Initial commit", sourceRemoteRepo.Branches[General.DefaultBranch].Tip.MessageShort);
    }

    [Fact]
    public async Task Delete_RemovesTheCheckout_AndDoesNothingWithoutOne()
    {
        AltinnAuthenticatedRepoEditingContext context = CreateCheckout(
            TestDataHelper.GenerateTestRepoName(),
            out string localRepoPath,
            out _
        );

        await Checkout.Delete(context);
        await Checkout.Delete(context);

        Assert.False(Directory.Exists(localRepoPath));
    }

    [Fact]
    public async Task EveryOperation_WaitsForWhatElseUsesTheCheckout()
    {
        AltinnAuthenticatedRepoEditingContext context = CreateCheckout(
            TestDataHelper.GenerateTestRepoName(),
            out _,
            out _
        );
        IAsyncDisposable otherRequest = await Locks.LockCheckout(context, TimeSpan.Zero);
        Task[] operations =
        [
            Checkout.Status(context),
            Checkout.Diff(context),
            Checkout.ChangedFiles(context),
            Checkout.Pull(context),
            Checkout.Share(context, "share"),
            Checkout.SwitchBranch(context, General.DefaultBranch),
            Checkout.DeleteBranch(context, "feature"),
            Checkout.DiscardChanges(context),
        ];

        await Task.Delay(200);
        Assert.All(operations, operation => Assert.False(operation.IsCompleted));

        await otherRequest.DisposeAsync();
        await Task.WhenAll(operations);
    }

    [Fact]
    public async Task Edit_HoldsTheLockUntilItIsDisposed()
    {
        AltinnAuthenticatedRepoEditingContext context = CreateCheckout(
            TestDataHelper.GenerateTestRepoName(),
            out string localRepoPath,
            out _
        );
        Task<List<RepositoryContent>> changedFiles;
        await using (IRepoEdit<IAppFiles> edit = await Checkout.Edit<IAppFiles>(context))
        {
            changedFiles = Checkout.ChangedFiles(context);
            await edit.Files.WriteTextByRelativePath("new.txt", "new");
            await Task.Delay(200);
            Assert.False(changedFiles.IsCompleted);
        }

        Assert.Equal("new", File.ReadAllText(Path.Join(localRepoPath, "new.txt")));
        Assert.Equal("new.txt", Assert.Single(await changedFiles).FilePath);
    }

    [Theory]
    [InlineData("ttd-content")]
    [InlineData("ttd-datamodels")]
    [InlineData("ttd-resources")]
    public async Task Edit_OfAnotherKindOfRepository_ThrowsAndReleasesTheLock(string repository)
    {
        ServiceRepositorySettings settings = new()
        {
            RepositoryLocation = Directory.CreateTempSubdirectory("repositories").FullName,
        };
        TrackDirectory(settings.RepositoryLocation);
        AltinnGitRepositoryFactory files = new(settings);
        Directory.CreateDirectory(files.GetRepositoryPath(_org, repository, _developer));
        RepoCheckout checkout = new(Git, Locks, files);
        AltinnRepoEditingContext context = AltinnRepoEditingContext.FromOrgRepoDeveloper(_org, repository, _developer);

        await Assert.ThrowsAsync<RepositoryKindException>(() => checkout.Edit<IAppFiles>(context));

        await using IAsyncDisposable _ = await Locks.LockCheckout(context, TimeSpan.Zero);
    }

    [Fact]
    public async Task LockCheckout_WhenSomethingElseHoldsItTheWholeTime_ThrowsThatTheCheckoutIsBusy()
    {
        AltinnRepoEditingContext context = AltinnRepoEditingContext.FromOrgRepoDeveloper(_org, "app", _developer);
        await using IAsyncDisposable _ = await Locks.LockCheckout(context, TimeSpan.Zero);

        await Assert.ThrowsAsync<CheckoutBusyException>(async () =>
            await Locks.LockCheckout(context, TimeSpan.FromMilliseconds(1))
        );
    }

    private CheckoutGit.CombineResult Combine(string localRepoPath, AltinnAuthenticatedRepoEditingContext context)
    {
        using Repository repo = new(localRepoPath);
        return Git.Combine(repo, context);
    }

    [Fact]
    public async Task Pull_RepoInitializedFromEmptyRemote_PullsRemoteChanges()
    {
        AltinnAuthenticatedRepoEditingContext authenticatedContext = CreateCheckoutOfEmptyRepository(
            out string localRepoPath
        );
        WriteFile(localRepoPath, "test.txt", "initial content");
        await Checkout.Share(authenticatedContext, "initial commit");
        string collaboratorRepoPath = $"{GetRemotePath(localRepoPath)}-collaborator";
        TrackDirectory(collaboratorRepoPath);
        Repository.Clone(GetRemotePath(localRepoPath), collaboratorRepoPath);

        CommitAndPushChange(collaboratorRepoPath, "remote-only.txt", "remote content", "remote update");

        RepoStatus status = await Checkout.Pull(authenticatedContext);

        Assert.Equal(DesignerRepositoryStatus.Ok, status.RepositoryStatus);
        Assert.True(File.Exists(Path.Join(localRepoPath, "remote-only.txt")));
    }

    [Theory]
    [InlineData("develop", "develop/test", false)]
    [InlineData("develop/test", "develop", false)]
    [InlineData("develop", "develop/test", true)]
    [InlineData("develop/test", "develop", true)]
    public async Task Pull_WhenARemoteBranchIsReplacedByOneNestedUnderOrAboveIt_PullsRemoteChanges(
        string replacedBranch,
        string replacementBranch,
        bool packedRefs
    )
    {
        string repoName = TestDataHelper.GenerateTestRepoName();
        AltinnAuthenticatedRepoEditingContext authenticatedContext = CreateCheckout(
            repoName,
            out string localRepoPath,
            out string collaboratorRepoPath
        );
        using (Repository collaboratorRepo = new(collaboratorRepoPath))
        {
            collaboratorRepo.CreateBranch(replacedBranch);
            collaboratorRepo.Network.Push(
                collaboratorRepo.Network.Remotes["origin"],
                $"refs/heads/{replacedBranch}",
                new PushOptions()
            );
        }
        Git.Fetch(authenticatedContext);
        if (packedRefs)
        {
            PackRef(localRepoPath, $"refs/remotes/origin/{replacedBranch}");
        }

        using (Repository collaboratorRepo = new(collaboratorRepoPath))
        {
            Remote origin = collaboratorRepo.Network.Remotes["origin"];
            collaboratorRepo.Network.Push(origin, $":refs/heads/{replacedBranch}", new PushOptions());
            collaboratorRepo.Branches.Remove(replacedBranch);
            collaboratorRepo.CreateBranch(replacementBranch);
            collaboratorRepo.Network.Push(origin, $"refs/heads/{replacementBranch}", new PushOptions());
        }
        CommitAndPushChange(collaboratorRepoPath, "remote-only.txt", "remote content", "remote update");
        File.WriteAllText(Path.Join(localRepoPath, "local-only.txt"), "local dirty content");

        RepoStatus status = await Checkout.Pull(authenticatedContext);

        Assert.Equal(DesignerRepositoryStatus.Ok, status.RepositoryStatus);
        Assert.True(File.Exists(Path.Join(localRepoPath, "remote-only.txt")));
        Assert.Equal("local dirty content", File.ReadAllText(Path.Join(localRepoPath, "local-only.txt")));
        using Repository localRepo = new(localRepoPath);
        Assert.Null(localRepo.Branches[$"origin/{replacedBranch}"]);
        Assert.NotNull(localRepo.Branches[$"origin/{replacementBranch}"]);
        Assert.Equal(
            $"refs/remotes/origin/{General.DefaultBranch}",
            Assert.IsType<SymbolicReference>(localRepo.Refs["refs/remotes/origin/HEAD"]).TargetIdentifier
        );
    }

    [Fact]
    public void Fetch_WhenTheRemoteCannotBeReached_KeepsTheTrackingRefs()
    {
        string repoName = TestDataHelper.GenerateTestRepoName();
        AltinnAuthenticatedRepoEditingContext authenticatedContext = CreateCheckout(
            repoName,
            out string localRepoPath,
            out _
        );
        using (Repository localRepo = new(localRepoPath))
        {
            localRepo.Network.Remotes.Update("origin", r => r.Url = $"{localRepo.Network.Remotes["origin"].Url}-moved");
        }

        Assert.Throws<LibGit2SharpException>(() => Git.Fetch(authenticatedContext));

        using Repository repo = new(localRepoPath);
        Assert.NotNull(repo.Branches[$"origin/{General.DefaultBranch}"]);
    }

    [Fact]
    public void Fetch_WhenATrackingRefIsLocked_KeepsTheTrackingRefs()
    {
        string repoName = TestDataHelper.GenerateTestRepoName();
        AltinnAuthenticatedRepoEditingContext authenticatedContext = CreateCheckout(
            repoName,
            out string localRepoPath,
            out string collaboratorRepoPath
        );
        using (Repository collaboratorRepo = new(collaboratorRepoPath))
        {
            // Sorts before the locked ref, so removing the refs in order would reach it first.
            collaboratorRepo.CreateBranch("aaa-other");
            collaboratorRepo.Network.Push(
                collaboratorRepo.Network.Remotes["origin"],
                "refs/heads/aaa-other",
                new PushOptions()
            );
        }
        Git.Fetch(authenticatedContext);
        CommitAndPushChange(collaboratorRepoPath, "remote-only.txt", "remote content", "remote update");
        File.WriteAllText(
            Path.Join(localRepoPath, ".git", "refs", "remotes", "origin", $"{General.DefaultBranch}.lock"),
            string.Empty
        );

        Assert.ThrowsAny<LibGit2SharpException>(() => Git.Fetch(authenticatedContext));

        using Repository repo = new(localRepoPath);
        Assert.NotNull(repo.Branches[$"origin/{General.DefaultBranch}"]);
        Assert.NotNull(repo.Branches["origin/aaa-other"]);
    }

    [Fact]
    public void Status_ReportsWhatLibGit2SharpReports()
    {
        // Arrange
        AltinnRepoEditingContext context = CreateEmptyTestRepository();
        List<(string, int)> expected;
        using (Repository repo = new(_repoDir))
        {
            File.WriteAllText(Path.Join(_repoDir, ".gitignore"), "*.log\n");
            Commands.Stage(repo, ".gitignore");
            CommitFiles(repo, "alice", HistoryTime(1), "same-size.txt", "other-size.txt", "deleted.txt", "moved.txt");
            File.WriteAllText(Path.Join(_repoDir, "same-size.txt"), "same-size.txt by bobby");
            File.AppendAllText(Path.Join(_repoDir, "other-size.txt"), " and more");
            File.Delete(Path.Join(_repoDir, "deleted.txt"));
            Commands.Move(repo, "moved.txt", "renamed.txt");
            File.WriteAllText(Path.Join(_repoDir, "staged.txt"), "staged");
            Commands.Stage(repo, "staged.txt");
            File.WriteAllText(Path.Join(_repoDir, "untracked.txt"), "untracked");
            Directory.CreateDirectory(Path.Join(_repoDir, "folder"));
            File.WriteAllText(Path.Join(_repoDir, "folder", "untracked.txt"), "untracked");
            File.WriteAllText(Path.Join(_repoDir, "ignored.log"), "ignored");
            expected = Statuses(
                repo.RetrieveStatus(new StatusOptions()).Select(item => (item.FilePath, (int)item.State))
            );
        }

        // Act
        RepoStatus status = Git.Status(context);

        // Assert
        Assert.Equal(8, expected.Count);
        Assert.Equal(expected, Statuses(status.ContentStatus.Select(item => (item.FilePath, (int)item.FileStatus))));
    }

    [Fact]
    public void Status_WithStaleStatDataInTheIndex_SavesItOnce()
    {
        // Arrange
        AltinnRepoEditingContext context = CreateEmptyTestRepository();
        using (Repository repo = new(_repoDir))
        {
            CommitFiles(repo, "alice", HistoryTime(1), "first.txt", "second.txt");
        }
        // The same content with other modification times, as when the share reports other times than were indexed.
        // Older than the index, so that no entry is racily clean, which git checks again on every call.
        File.SetLastWriteTimeUtc(Path.Join(_repoDir, "first.txt"), DateTime.UtcNow.AddHours(-1));
        File.SetLastWriteTimeUtc(Path.Join(_repoDir, "second.txt"), DateTime.UtcNow.AddHours(-1));
        string indexPath = Path.Join(_repoDir, ".git", "index");
        byte[] indexBefore = File.ReadAllBytes(indexPath);

        // Act
        RepoStatus first = Git.Status(context);
        byte[] indexAfterFirst = File.ReadAllBytes(indexPath);
        DateTime indexWrittenAfterFirst = File.GetLastWriteTimeUtc(indexPath);
        RepoStatus second = Git.Status(context);

        // Assert
        Assert.Empty(first.ContentStatus);
        Assert.Empty(second.ContentStatus);
        Assert.NotEqual(indexBefore, indexAfterFirst);
        Assert.Equal(indexWrittenAfterFirst, File.GetLastWriteTimeUtc(indexPath));
    }

    [Fact]
    public void Status_DuringAConflictedMerge_SavesStatDataAndKeepsTheConflict()
    {
        // Arrange
        AltinnRepoEditingContext context = CreateEmptyTestRepository();
        List<(string, int)> expected;
        using (Repository repo = new(_repoDir))
        {
            CommitFiles(repo, "alice", HistoryTime(1), "conflicted.txt", "unchanged.txt");
            Branch other = repo.CreateBranch("other");
            CommitFiles(repo, "bob", HistoryTime(2), "conflicted.txt");
            Commands.Checkout(repo, other);
            CommitFiles(repo, "carol", HistoryTime(3), "conflicted.txt");
            Commands.Checkout(repo, repo.Branches[General.DefaultBranch]);
            LibGit2Sharp.Signature merger = new("dave", "dave@test.com", HistoryTime(4));
            Assert.Equal(MergeStatus.Conflicts, repo.Merge(other, merger).Status);
            expected = Statuses(
                repo.RetrieveStatus(new StatusOptions()).Select(item => (item.FilePath, (int)item.State))
            );
        }
        File.SetLastWriteTimeUtc(Path.Join(_repoDir, "unchanged.txt"), DateTime.UtcNow.AddHours(-1));
        string indexPath = Path.Join(_repoDir, ".git", "index");
        byte[] indexBefore = File.ReadAllBytes(indexPath);

        // Act
        RepoStatus status = Git.Status(context);

        // Assert
        Assert.True(status.HasMergeConflict);
        Assert.Equal(expected, Statuses(status.ContentStatus.Select(item => (item.FilePath, (int)item.FileStatus))));
        Assert.NotEqual(indexBefore, File.ReadAllBytes(indexPath));
        using Repository after = new(_repoDir);
        Assert.Equal("conflicted.txt", Assert.Single(after.Index.Conflicts).Ours.Path);
        Assert.Equal(CurrentOperation.Merge, after.Info.CurrentOperation);
    }

    [Fact]
    public void Status_WhenTheIndexIsLocked_ReportsWithoutChangingTheIndex()
    {
        // Arrange
        AltinnRepoEditingContext context = CreateEmptyTestRepository();
        using (Repository repo = new(_repoDir))
        {
            CommitFiles(repo, "alice", HistoryTime(1), "first.txt");
        }
        File.SetLastWriteTimeUtc(Path.Join(_repoDir, "first.txt"), DateTime.UtcNow.AddHours(-1));
        File.WriteAllText(Path.Join(_repoDir, "untracked.txt"), "untracked");
        string indexPath = Path.Join(_repoDir, ".git", "index");
        byte[] indexBefore = File.ReadAllBytes(indexPath);
        File.WriteAllText(indexPath + ".lock", "");

        // Act
        RepoStatus status = Git.Status(context);

        // Assert
        RepositoryContent content = Assert.Single(status.ContentStatus);
        Assert.Equal("untracked.txt", content.FilePath);
        Assert.Equal(indexBefore, File.ReadAllBytes(indexPath));
        Assert.True(File.Exists(indexPath + ".lock"));
    }

    [Fact]
    public void Status_WithAnotherBranchAhead_CountsTheCheckedOutBranch()
    {
        // Arrange
        AltinnRepoEditingContext context = CreateEmptyTestRepository();
        using (Repository repo = new(_repoDir))
        {
            CommitFiles(repo, "alice", HistoryTime(1), "first.txt");
            repo.Network.Remotes.Add("origin", "https://test.gitea.com/ttd/repo.git");
            SetRemoteDefaultBranch(repo, repo.Head.Tip);
            repo.Refs.Add("refs/remotes/origin/another", repo.Head.Tip.Id);

            // The other branch comes first, and has a commit that is not on origin.
            Branch another = repo.CreateBranch("another");
            Commands.Checkout(repo, another);
            CommitFiles(repo, "bob", HistoryTime(2), "second.txt");
            Commands.Checkout(repo, repo.Branches[General.DefaultBranch]);
            foreach (Branch branch in new[] { repo.Branches["another"], repo.Head })
            {
                repo.Branches.Update(
                    branch,
                    updater => updater.Remote = "origin",
                    updater => updater.UpstreamBranch = branch.CanonicalName
                );
            }
        }

        // Act
        RepoStatus status = Git.Status(context);

        // Assert
        Assert.Equal(General.DefaultBranch, status.CurrentBranch);
        Assert.Equal(0, status.AheadBy);
        Assert.Equal(0, status.BehindBy);
    }

    private static List<(string, int)> Statuses(IEnumerable<(string, int)> statuses) =>
        statuses.OrderBy(status => status.Item1, StringComparer.Ordinal).ToList();

    private AltinnAuthenticatedRepoEditingContext CreateCheckoutOfEmptyRepository(out string localRepoPath)
    {
        string repoName = TestDataHelper.GenerateTestRepoName();
        localRepoPath = TestDataHelper.GetTestDataRepositoryDirectory(_org, repoName, _developer);
        string remoteRepoPath = $"{TestDataHelper.GetTestDataRemoteRepository(_org, repoName)}.git";
        TrackDirectory(localRepoPath);
        TrackDirectory(remoteRepoPath);
        Repository.Init(remoteRepoPath, true);
        using (Repository remoteRepo = new(remoteRepoPath))
        {
            remoteRepo.Refs.UpdateTarget("HEAD", $"refs/heads/{General.DefaultBranch}");
        }
        Repository.Clone(remoteRepoPath, localRepoPath);
        return AltinnAuthenticatedRepoEditingContext.FromOrgRepoDeveloperToken(
            _org,
            repoName,
            _developer,
            "dummytoken"
        );
    }

    /// <summary>
    /// Moves a loose ref into packed-refs, as git gc does.
    /// </summary>
    private static void PackRef(string repoPath, string canonicalName)
    {
        string looseRefPath = Path.Join(repoPath, ".git", canonicalName);
        string sha = File.ReadAllText(looseRefPath).Trim();
        File.AppendAllText(Path.Join(repoPath, ".git", "packed-refs"), $"{sha} {canonicalName}\n");
        File.Delete(looseRefPath);
    }
}
