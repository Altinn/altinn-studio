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
using Designer.Tests.Utils;
using LibGit2Sharp;
using Xunit;
using DesignerRepositoryStatus = Altinn.Studio.Designer.Enums.RepositoryStatus;
using FileStatus = LibGit2Sharp.FileStatus;
using RepositoryStatus = LibGit2Sharp.RepositoryStatus;

namespace Designer.Tests.Services.Checkouts;

public class FolderHistoryReaderTests : CheckoutTestsBase
{
    private FolderHistoryReader Reader => new(Settings);

    [Fact]
    public void ReadTopLevelFolders_ReturnsFirstAuthorAndLastChangePerFolder()
    {
        // Arrange
        AltinnRepoEditingContext context = CreateEmptyTestRepository();
        using (Repository repo = new(_repoDir))
        {
            CommitFiles(repo, "alice", HistoryTime(1), "first/first_resource.json", "README.md");
            CommitFiles(repo, "bob", HistoryTime(2), "second/second_resource.json");
            CommitFiles(repo, "carol", HistoryTime(3), "first/first_policy.xml");
            SetRemoteDefaultBranch(repo, repo.Head.Tip);
        }

        // Act
        Dictionary<string, FolderHistory> history = Reader.ReadTopLevelFolders(context);

        // Assert
        Assert.Equal(2, history.Count);
        Assert.Equal(new FolderHistory("alice", HistoryTime(3)), history["first"]);
        Assert.Equal(new FolderHistory("bob", HistoryTime(2)), history["second"]);
    }

    [Fact]
    public void ReadTopLevelFolders_IgnoresCommitsThatAreNotOnTheRemoteDefaultBranch()
    {
        // Arrange
        AltinnRepoEditingContext context = CreateEmptyTestRepository();
        using (Repository repo = new(_repoDir))
        {
            CommitFiles(repo, "alice", HistoryTime(1), "first/first_resource.json");
            SetRemoteDefaultBranch(repo, repo.Head.Tip);
            CommitFiles(repo, "bob", HistoryTime(2), "first/first_policy.xml", "second/second_resource.json");
        }

        // Act
        Dictionary<string, FolderHistory> history = Reader.ReadTopLevelFolders(context);

        // Assert
        Assert.Equal(new FolderHistory("alice", HistoryTime(1)), Assert.Single(history).Value);
    }

    [Fact]
    public void ReadTopLevelFolders_AttributesMergedChangesToTheCommitsThatMadeThem()
    {
        // Arrange
        AltinnRepoEditingContext context = CreateEmptyTestRepository();
        using (Repository repo = new(_repoDir))
        {
            CommitFiles(repo, "alice", HistoryTime(1), "first/first_resource.json", "second/second_resource.json");
            Branch featureBranch = repo.CreateBranch("feature");
            Commands.Checkout(repo, featureBranch);
            CommitFiles(repo, "bob", HistoryTime(2), "second/second_policy.xml");
            Commands.Checkout(repo, repo.Branches[General.DefaultBranch]);
            CommitFiles(repo, "carol", HistoryTime(3), "first/first_policy.xml");
            LibGit2Sharp.Signature merger = new("dave", "dave@test.com", HistoryTime(4));
            repo.Merge(
                featureBranch,
                merger,
                new MergeOptions { FastForwardStrategy = FastForwardStrategy.NoFastForward }
            );
            SetRemoteDefaultBranch(repo, repo.Head.Tip);
        }

        // Act
        Dictionary<string, FolderHistory> history = Reader.ReadTopLevelFolders(context);

        // Assert
        Assert.Equal(new FolderHistory("alice", HistoryTime(3)), history["first"]);
        Assert.Equal(new FolderHistory("alice", HistoryTime(2)), history["second"]);
    }

    [Fact]
    public void ReadTopLevelFolders_SkipsChangesAMergeDiscardedAndCountsMergesThatChangedAFolder()
    {
        // Arrange
        AltinnRepoEditingContext context = CreateEmptyTestRepository();
        using (Repository repo = new(_repoDir))
        {
            CommitFiles(repo, "alice", HistoryTime(1), "first/first_resource.json", "second/second_resource.json");
            Branch featureBranch = repo.CreateBranch("feature");
            Commands.Checkout(repo, featureBranch);
            CommitFiles(repo, "bob", HistoryTime(2), "first/first_resource.json", "second/second_resource.json");
            LibGit2Sharp.Commit featureTip = repo.Head.Tip;
            Commands.Checkout(repo, repo.Branches[General.DefaultBranch]);
            CommitFiles(repo, "carol", HistoryTime(3), "third/third_resource.json");
            LibGit2Sharp.Commit defaultBranchTip = repo.Head.Tip;

            // The merge keeps the default branch's version of "first" and resolves "second" to new content.
            TreeDefinition mergedTree = TreeDefinition.From(defaultBranchTip.Tree);
            using MemoryStream resolvedContent = new("resolved"u8.ToArray());
            mergedTree.Add(
                "second/second_resource.json",
                repo.ObjectDatabase.CreateBlob(resolvedContent),
                Mode.NonExecutableFile
            );
            LibGit2Sharp.Signature merger = new("dave", "dave@test.com", HistoryTime(4));
            LibGit2Sharp.Commit merge = repo.ObjectDatabase.CreateCommit(
                merger,
                merger,
                "Merge feature",
                repo.ObjectDatabase.CreateTree(mergedTree),
                [defaultBranchTip, featureTip],
                prettifyMessage: true
            );
            SetRemoteDefaultBranch(repo, merge);
        }

        // Act
        Dictionary<string, FolderHistory> history = Reader.ReadTopLevelFolders(context);

        // Assert
        Assert.Equal(new FolderHistory("alice", HistoryTime(1)), history["first"]);
        Assert.Equal(new FolderHistory("alice", HistoryTime(4)), history["second"]);
        Assert.Equal(new FolderHistory("carol", HistoryTime(3)), history["third"]);
    }

    [Fact]
    public void ReadTopLevelFolders_CancelledToken_ThrowsOperationCanceledException()
    {
        // Arrange
        AltinnRepoEditingContext context = CreateEmptyTestRepository();
        using (Repository repo = new(_repoDir))
        {
            CommitFiles(repo, "alice", HistoryTime(1), "first/first_resource.json");
            SetRemoteDefaultBranch(repo, repo.Head.Tip);
        }

        // Act and assert
        Assert.Throws<OperationCanceledException>(() =>
            Reader.ReadTopLevelFolders(context, new CancellationToken(canceled: true))
        );
    }

    [Fact]
    public void ReadTopLevelFolders_WithoutRemoteDefaultBranch_ReturnsEmpty()
    {
        // Arrange
        AltinnRepoEditingContext context = CreateEmptyTestRepository();
        using (Repository repo = new(_repoDir))
        {
            CommitFiles(repo, "alice", HistoryTime(1), "first/first_resource.json");
        }

        // Act
        Dictionary<string, FolderHistory> history = Reader.ReadTopLevelFolders(context);

        // Assert
        Assert.Empty(history);
    }

    [Fact]
    public void ReadTopLevelFolders_FolderIsNotAGitRepository_ReturnsEmpty()
    {
        // Arrange
        string repoName = TestDataHelper.GenerateTestRepoName();
        _repoDir = TestDataHelper.GetTestDataRepositoryDirectory(_org, repoName, _developer);
        Directory.CreateDirectory(Path.Join(_repoDir, "first"));
        AltinnRepoEditingContext context = AltinnRepoEditingContext.FromOrgRepoDeveloper(_org, repoName, _developer);

        // Act
        Dictionary<string, FolderHistory> history = Reader.ReadTopLevelFolders(context);

        // Assert
        Assert.Empty(history);
    }
}
