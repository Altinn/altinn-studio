using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Constants;
using Altinn.Studio.Designer.Exceptions.SourceControl;
using Altinn.Studio.Designer.Models;
using Altinn.Studio.Designer.Services.Implementation.Organisation;
using Designer.Tests.Services.Checkouts;
using Designer.Tests.Utils;
using LibGit2Sharp;
using Xunit;

namespace Designer.Tests.Services;

public class OrgLibraryPublisherTests : CheckoutTestsBase
{
    private readonly AltinnAuthenticatedRepoEditingContext _context;
    private readonly string _localPath;
    private readonly string _collaboratorPath;
    private readonly string _initialCommit;

    private OrgLibraryPublisher Publisher => new(Git, Remote, Locks, Files);

    public OrgLibraryPublisherTests()
    {
        _context = CreateCheckout(TestDataHelper.GenerateTestRepoName(), out _localPath, out _collaboratorPath);
        using Repository repo = new(_localPath);
        _initialCommit = repo.Head.Tip.Sha;
    }

    [Fact]
    public async Task Publish_OnTheLatestCommit_PushesOneCommitWithTheFiles()
    {
        await Publish(_initialCommit, "code-list.json", "[]");

        AssertPublished("code-list.json", parent: _initialCommit);
    }

    [Fact]
    public async Task Publish_WithoutACheckout_ClonesTheRepository()
    {
        Directory.Delete(_localPath, true);

        await Publish(_initialCommit, "code-list.json", "[]");

        AssertPublished("code-list.json", parent: _initialCommit);
    }

    [Fact]
    public async Task Publish_FromAnotherBranch_PublishesToTheDefaultBranch()
    {
        using (Repository repo = new(_localPath))
        {
            Commands.Checkout(repo, repo.CreateBranch("feature"));
        }

        await Publish(_initialCommit, "code-list.json", "[]");

        AssertPublished("code-list.json", parent: _initialCommit);
    }

    [Fact]
    public async Task Publish_OnAnOlderCommit_KeepsWhatOthersPublishedSince()
    {
        string theirCommit = CommitAndPushChange(_collaboratorPath, "theirs.json", "{}", "their change");
        bool sawTheirFile = true;

        await Publisher.Publish(
            _context,
            _initialCommit,
            "update",
            (_, _) =>
            {
                sawTheirFile = File.Exists(Path.Join(_localPath, "theirs.json"));
                WriteFile(_localPath, "mine.json", "{}");
                return Task.CompletedTask;
            }
        );

        Assert.False(sawTheirFile);
        AssertPublished("mine.json", parent: theirCommit);
        Assert.True(File.Exists(Path.Join(_localPath, "theirs.json")));
        using Repository repo = new(_localPath);
        Assert.Equal([General.DefaultBranch], repo.Branches.Where(b => !b.IsRemote).Select(b => b.FriendlyName));
    }

    [Fact]
    public async Task Publish_WhenOthersChangedTheSameLines_PushesTheChangesInABranchOfTheirOwn()
    {
        string theirCommit = CommitAndPushChange(_collaboratorPath, "test.txt", "theirs", "their change");

        // Again, because the branch of the first conflict is then in the way.
        for (int i = 0; i < 2; i++)
        {
            await Assert.ThrowsAsync<NonFastForwardException>(() => Publish(_initialCommit, "test.txt", $"mine {i}"));

            using Repository remoteRepo = new(GetRemotePath(_localPath));
            Assert.Equal(theirCommit, remoteRepo.Branches[General.DefaultBranch].Tip.Sha);
            LibGit2Sharp.Commit mine = remoteRepo
                .Branches[OrgLibraryPublisher.ConflictBranchName(_context.Developer)]
                .Tip;
            Assert.Equal($"mine {i}", ((Blob)mine["test.txt"].Target).GetContentText());
            Assert.Equal(_initialCommit, Assert.Single(mine.Parents).Sha);
        }

        // The next publish starts from the default branch again.
        await Publish(theirCommit, "code-list.json", "[]");
        AssertPublished("code-list.json", parent: theirCommit);
    }

    [Fact]
    public async Task Publish_WhenTheCheckoutCannotBeUpdated_PublishesNothing()
    {
        string theirCommit = CommitAndPushChange(_collaboratorPath, "test.txt", "theirs", "their change");
        WriteFile(_localPath, "test.txt", "uncommitted");

        await Assert.ThrowsAsync<NonFastForwardException>(() => Publish(theirCommit, "code-list.json", "[]"));

        Assert.False(File.Exists(Path.Join(_localPath, "code-list.json")));
        using Repository remoteRepo = new(GetRemotePath(_localPath));
        Assert.Equal(theirCommit, remoteRepo.Branches[General.DefaultBranch].Tip.Sha);
    }

    [Fact]
    public async Task Publish_OnACommitThatDoesNotExist_Throws()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => Publish(new string('1', 40), "code-list.json", "[]"));
    }

    [Fact]
    public async Task Publish_HoldsTheLockWhileItWritesTheFiles()
    {
        await Publisher.Publish(
            _context,
            _initialCommit,
            "update",
            async (_, _) =>
                await Assert.ThrowsAsync<CheckoutBusyException>(async () =>
                    await Locks.LockCheckout(_context, TimeSpan.Zero)
                )
        );

        await using IAsyncDisposable _ = await Locks.LockCheckout(_context, TimeSpan.Zero);
    }

    private Task Publish(string baseCommitSha, string filePath, string content) =>
        Publisher.Publish(
            _context,
            baseCommitSha,
            "update",
            (_, _) =>
            {
                WriteFile(_localPath, filePath, content);
                return Task.CompletedTask;
            }
        );

    private void AssertPublished(string filePath, string parent)
    {
        using Repository remoteRepo = new(GetRemotePath(_localPath));
        LibGit2Sharp.Commit tip = remoteRepo.Branches[General.DefaultBranch].Tip;
        Assert.Equal("update", tip.MessageShort);
        Assert.Equal(parent, Assert.Single(tip.Parents).Sha);
        Assert.NotNull(tip[filePath]);
    }
}
