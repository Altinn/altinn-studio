using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Claims;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Clients.Interfaces;
using Altinn.Studio.Designer.Configuration;
using Altinn.Studio.Designer.Constants;
using Altinn.Studio.Designer.Exceptions;
using Altinn.Studio.Designer.Exceptions.SourceControl;
using Altinn.Studio.Designer.Models;
using Altinn.Studio.Designer.Services.Implementation;
using Altinn.Studio.Designer.Services.Implementation.Assistant;
using Altinn.Studio.Designer.Services.Interfaces;
using Designer.Tests.Utils;
using LibGit2Sharp;
using Microsoft.AspNetCore.Http;
using Moq;
using Xunit;
using DesignerRepositoryStatus = Altinn.Studio.Designer.Enums.RepositoryStatus;

namespace Designer.Tests.Services;

public class SourceControlServiceTest : IDisposable
{
    private Mock<IHttpContextAccessor> _httpContextAccessorMock;
    private Mock<IGiteaClient> _giteaClientMock;
    private ServiceRepositorySettings _settings;
    private Mock<HttpContext> _httpContextMock;
    private SourceControlService _sourceControlService;

    private readonly string _org = "ttd";
    private readonly string _developer = "testUser";
    private string _repoDir;
    private readonly List<string> _extraDirsToCleanUp = [];

    private void Setup()
    {
        // Setup mocks
        _httpContextAccessorMock = new Mock<IHttpContextAccessor>();
        _giteaClientMock = new Mock<IGiteaClient>();
        _httpContextMock = new Mock<HttpContext>();
        _httpContextMock
            .Setup(x => x.User)
            .Returns(new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, "testUser")], "mock")));

        // Setup settings with a test repository location
        _settings = new ServiceRepositorySettings
        {
            RepositoryLocation = TestDataHelper.GetTestDataRepositoriesRootDirectory(),
            RepositoryBaseURL = "https://test.gitea.com",
        };

        // Setup HttpContextAccessor to return mock HttpContext
        _httpContextAccessorMock.Setup(x => x.HttpContext).Returns(_httpContextMock.Object);

        Mock<IGitServerAuthHeadersProvider> gitServerAuthHeadersProviderMock = new();
        gitServerAuthHeadersProviderMock.Setup(x => x.GetAuthHeaders()).Returns([]);

        // Create the service under test
        _sourceControlService = new SourceControlService(
            _settings,
            _giteaClientMock.Object,
            gitServerAuthHeadersProviderMock.Object
        );
    }

    [Fact]
    public void DeleteLocalBranchIfExists()
    {
        // Arrange
        string repoName = TestDataHelper.GenerateTestRepoName();
        string branchName = "feature-branch-to-delete";
        AltinnRepoEditingContext context = CreateTestRepository(repoName, branchName);

        // Act
        using (Repository repo = new(_repoDir))
        {
            Assert.Contains(repo.Branches, b => b.FriendlyName == branchName);
        }

        _sourceControlService.DeleteLocalBranchIfExists(context, branchName);

        // Assert
        using Repository finalRepoState = new(_repoDir);
        Assert.NotNull(finalRepoState);
        Assert.NotEmpty(finalRepoState.Branches);
        Assert.DoesNotContain(finalRepoState.Branches, b => b.FriendlyName == branchName);
    }

    [Fact]
    public void CreateLocalBranch()
    {
        // Arrange
        string repoName = TestDataHelper.GenerateTestRepoName();
        string branchName = "new-feature-branch";
        string commitSha = null;
        AltinnRepoEditingContext context = CreateTestRepository(repoName);

        // Act
        _sourceControlService.CreateLocalBranch(context, branchName, commitSha);

        // Assert
        using Repository finalRepoState = new(_repoDir);
        Assert.NotNull(finalRepoState);
        Assert.NotEmpty(finalRepoState.Branches);
        Assert.Equal(2, finalRepoState.Branches.Count()); // master + new branch
        Assert.Contains(finalRepoState.Branches, b => b.FriendlyName == branchName);
    }

    [Fact]
    public void CreateLocalBranch_WithCommitSha()
    {
        // Arrange
        string repoName = TestDataHelper.GenerateTestRepoName();
        string branchName = "new-feature-branch";
        AltinnRepoEditingContext context = CreateTestRepository(repoName);
        string defaultBranchName = GetHeadBranchName();
        string commitSha;
        using (Repository repo = new(_repoDir))
        {
            commitSha = repo.Head.Tip.Sha;
        }

        AddFileToRepo();
        _sourceControlService.CommitToLocalRepo(context, "commitMessage");

        // Act
        _sourceControlService.CreateLocalBranch(context, branchName, commitSha);

        // Assert
        using Repository finalRepoState = new(_repoDir);
        Assert.NotNull(finalRepoState);
        Assert.NotEmpty(finalRepoState.Branches);
        Assert.Equal(2, finalRepoState.Branches.Count()); // master + new branch
        Branch createdBranch = finalRepoState.Branches.Single(b => b.FriendlyName == branchName);
        Assert.NotNull(createdBranch);
        Assert.Equal(commitSha, createdBranch.Tip.Sha);
        Branch defaultBranch = finalRepoState.Branches.Single(b => b.FriendlyName == defaultBranchName);
        Assert.Equal("commitMessage", defaultBranch.Tip.MessageShort);
    }

    [Fact]
    public void CommitToLocalRepo()
    {
        // Arrange
        string repoName = TestDataHelper.GenerateTestRepoName();
        string commitMessage = "fixed everything!";
        AltinnRepoEditingContext context = CreateTestRepository(repoName);

        // Act
        AddFileToRepo();
        _sourceControlService.CommitToLocalRepo(context, commitMessage);

        // Assert
        using Repository finalRepoState = new(_repoDir);
        Assert.NotNull(finalRepoState);
        Assert.NotEmpty(finalRepoState.Commits);
        Assert.Equal(2, finalRepoState.Commits.Count()); // Initial commit + new commit
        Assert.Equal(commitMessage, finalRepoState.Head.Tip.MessageShort);
    }

    [Fact]
    public void CommitToLocalRepo_AfterAssistantChanges_NamesTheAssistantAsCoAuthorOnce()
    {
        AltinnRepoEditingContext context = CreateTestRepository(TestDataHelper.GenerateTestRepoName());
        AddFileToRepo();
        AssistantAttribution.Mark(Path.Join(_repoDir, ".git"));

        _sourceControlService.CommitToLocalRepo(context, "Legg til engelske tekster");
        AddFileToRepo("second-file.txt");
        _sourceControlService.CommitToLocalRepo(context, "Neste endring");

        using Repository repo = new(_repoDir);
        Assert.Equal("Neste endring", repo.Head.Tip.Message.TrimEnd());
        Assert.Equal(
            $"Legg til engelske tekster\n\n{AssistantAttribution.Trailer}",
            repo.Head.Tip.Parents.Single().Message.TrimEnd()
        );
    }

    [Fact]
    public void PushChangesForRepository_AfterAssistantChanges_NamesTheAssistantAsCoAuthorOnce()
    {
        AltinnAuthenticatedRepoEditingContext authenticatedContext = CreateTrackedRepositoryForPull(
            TestDataHelper.GenerateTestRepoName(),
            out string localRepoPath,
            out _
        );
        WriteFile(localRepoPath, "App/config/texts/resource.en.json", "{}");
        AssistantAttribution.Mark(Path.Join(localRepoPath, ".git"));

        _sourceControlService.PushChangesForRepository(authenticatedContext, new CommitInfo { Message = "Del" });
        WriteFile(localRepoPath, "App/config/texts/resource.nn.json", "{}");
        _sourceControlService.PushChangesForRepository(authenticatedContext, new CommitInfo { Message = "Del igjen" });

        using Repository repo = new(localRepoPath);
        Assert.Equal("Del igjen", repo.Head.Tip.Message.TrimEnd());
        Assert.Equal($"Del\n\n{AssistantAttribution.Trailer}", repo.Head.Tip.Parents.Single().Message.TrimEnd());
    }

    [Fact]
    public void DiscardLocalChanges_ForgetsTheAssistantChanges()
    {
        AltinnRepoEditingContext context = CreateTestRepository(TestDataHelper.GenerateTestRepoName());
        AddFileToRepo();
        AssistantAttribution.Mark(Path.Join(_repoDir, ".git"));

        _sourceControlService.DiscardLocalChanges(context);

        Assert.False(AssistantAttribution.IsMarked(Path.Join(_repoDir, ".git")));
    }

    [Fact]
    public void CheckoutRepoOnBranch()
    {
        // Arrange
        string repoName = TestDataHelper.GenerateTestRepoName();
        AltinnRepoEditingContext context = CreateTestRepository(repoName);
        string branchName = "new-feature-branch";

        _sourceControlService.CreateLocalBranch(context, branchName);

        // Act
        _sourceControlService.CheckoutRepoOnBranch(context, branchName);

        using Repository repository = new(_repoDir);

        // Assert
        Assert.Equal(2, repository.Branches.Count()); // new-feature-branch + master
        Assert.Equal(branchName, repository.Head.FriendlyName);
    }

    [Fact]
    public void RebaseOntoDefaultBranch()
    {
        // Arrange
        string repoName = TestDataHelper.GenerateTestRepoName();
        AltinnRepoEditingContext context = CreateTestRepository(repoName);
        string defaultBranchName = GetHeadBranchName();
        string branchName = "new-feature-branch";
        string commitMessageFeature = "broke it again!";
        string commitMessageMaster = "fixed everything!";

        // Create a branch and add a commit
        _sourceControlService.CreateLocalBranch(context, branchName);
        _sourceControlService.CheckoutRepoOnBranch(context, branchName);
        AddFileToRepo("file-on-feature-branch");
        _sourceControlService.CommitToLocalRepo(context, commitMessageFeature);

        // Add a commit to master
        _sourceControlService.CheckoutRepoOnBranch(context, defaultBranchName);
        AddFileToRepo("file-on-master");
        _sourceControlService.CommitToLocalRepo(context, commitMessageMaster);

        // Act
        _sourceControlService.CheckoutRepoOnBranch(context, branchName);
        _sourceControlService.RebaseOntoDefaultBranch(context);

        // Assert
        using Repository repository = new(_repoDir);
        Assert.Equal(2, repository.Branches.Count()); // new-feature-branch + master
        Branch defaultBranch = repository.Branches.First(b => b.FriendlyName == defaultBranchName);
        Assert.Equal(2, defaultBranch.Commits.Count());
        Assert.Equal(commitMessageMaster, defaultBranch.Tip.MessageShort);

        Branch feature = repository.Branches.First(b => b.FriendlyName == branchName);
        Assert.Equal(3, feature.Commits.Count());
        Assert.Equal(commitMessageFeature, feature.Tip.MessageShort);
    }

    [Fact]
    public void MergeBranchIntoHead()
    {
        // Arrange
        string repoName = TestDataHelper.GenerateTestRepoName();
        AltinnRepoEditingContext context = CreateTestRepository(repoName);
        string defaultBranchName = GetHeadBranchName();
        string branchName = "new-feature-branch";
        string commitMessage = "broke it again!";

        // Create a branch and add a commit
        _sourceControlService.CreateLocalBranch(context, branchName);
        _sourceControlService.CheckoutRepoOnBranch(context, branchName);
        AddFileToRepo("file-on-feature-branch");
        _sourceControlService.CommitToLocalRepo(context, commitMessage);

        // Act
        _sourceControlService.CheckoutRepoOnBranch(context, defaultBranchName);
        _sourceControlService.MergeBranchIntoHead(context, branchName);

        // Assert
        using Repository repository = new(_repoDir);
        Branch defaultBranch = repository.Branches.First(b => b.FriendlyName == defaultBranchName);
        Assert.Equal(2, defaultBranch.Commits.Count());
        Assert.Equal(commitMessage, defaultBranch.Tip.MessageShort);
    }

    [Fact]
    public async Task DeleteRepository_GiteaServiceIsCalled()
    {
        // Arrange
        string org = "ttd";
        string origApp = "hvem-er-hvem";
        string app = TestDataHelper.GenerateTestRepoName(origApp);
        string developer = "testUser";
        AltinnRepoEditingContext editingContext = AltinnRepoEditingContext.FromOrgRepoDeveloper(org, app, developer);

        await TestDataHelper.CopyRepositoryForTest(org, origApp, developer, app);

        Mock<IGiteaClient> mock = new();
        mock.Setup(m => m.DeleteRepository(org, app)).ReturnsAsync(true);

        SourceControlService sut = GetServiceForTest(developer, mock);

        // Act
        await sut.DeleteRepository(editingContext);
        string expectedPath = TestDataHelper.GetTestDataRepositoryDirectory(org, app, developer);

        // Assert
        mock.VerifyAll();
        Assert.False(Directory.Exists(expectedPath));
    }

    [Fact]
    public void GetChangedContent_OnMasterBranch_ReturnsUncommittedChanges()
    {
        // Arrange
        string repoName = TestDataHelper.GenerateTestRepoName();
        AltinnAuthenticatedRepoEditingContext authenticatedContext =
            AltinnAuthenticatedRepoEditingContext.FromEditingContext(CreateTestRepository(repoName), "dummytoken");

        string testFile = Path.Join(_repoDir, "uncommitted-file.txt");
        File.WriteAllText(testFile, "This is new content");

        // Act
        var result = _sourceControlService.GetChangedContent(authenticatedContext);

        // Assert
        Assert.Single(result);
        Assert.Contains("uncommitted-file.txt", result.Keys);
    }

    [Fact]
    public void GetChangedContent_OnFeatureBranch_ReturnsOnlyUncommittedChanges()
    {
        // Arrange
        string repoName = TestDataHelper.GenerateTestRepoName();
        const string BranchName = "feature-branch";
        var context = CreateTestRepository(repoName);
        AltinnAuthenticatedRepoEditingContext authenticatedContext =
            AltinnAuthenticatedRepoEditingContext.FromEditingContext(context, "dummytoken");

        // Create feature branch and commit a file
        _sourceControlService.CreateLocalBranch(context, BranchName);
        _sourceControlService.CheckoutRepoOnBranch(context, BranchName);

        string committedFile = Path.Join(_repoDir, "committed-on-feature.txt");
        File.WriteAllText(committedFile, "Committed content");

        using (var repo = new Repository(_repoDir))
        {
            Commands.Stage(repo, "committed-on-feature.txt");
            var signature = new LibGit2Sharp.Signature(_developer, $"{_developer}@test.com", DateTimeOffset.Now);
            repo.Commit("Add file on feature branch", signature, signature);
        }

        // Add uncommitted file
        string uncommittedFile = Path.Join(_repoDir, "uncommitted-on-feature.txt");
        File.WriteAllText(uncommittedFile, "Uncommitted content");

        // Act
        var result = _sourceControlService.GetChangedContent(authenticatedContext);

        // Assert
        Assert.Single(result);
        Assert.Contains("uncommitted-on-feature.txt", result.Keys);
        Assert.DoesNotContain("committed-on-feature.txt", result.Keys);
    }

    [Fact]
    public void GetChangedContent_NoChanges_ReturnsEmptyDictionary()
    {
        // Arrange
        string repoName = TestDataHelper.GenerateTestRepoName();
        AltinnAuthenticatedRepoEditingContext authenticatedContext =
            AltinnAuthenticatedRepoEditingContext.FromEditingContext(CreateTestRepository(repoName), "dummytoken");

        // Act
        var result = _sourceControlService.GetChangedContent(authenticatedContext);

        // Assert
        Assert.Empty(result);
    }

    [Fact]
    public void PullRemoteChanges_DirtyAndOnlyBehind_FastForwardsWithoutLosingLocalChanges()
    {
        string repoName = TestDataHelper.GenerateTestRepoName();
        AltinnAuthenticatedRepoEditingContext authenticatedContext = CreateTrackedRepositoryForPull(
            repoName,
            out string localRepoPath,
            out string collaboratorRepoPath
        );

        CommitAndPushChange(collaboratorRepoPath, "remote-only.txt", "remote content", "remote update");
        File.WriteAllText(Path.Join(localRepoPath, "local-only.txt"), "local dirty content");

        RepoStatus status = _sourceControlService.PullRemoteChanges(authenticatedContext);

        Assert.Equal(DesignerRepositoryStatus.Ok, status.RepositoryStatus);
        using Repository localRepo = new(localRepoPath);
        Assert.True(localRepo.RetrieveStatus(new StatusOptions()).IsDirty);
        Assert.Empty(localRepo.Index.Conflicts);
        Assert.True(File.Exists(Path.Join(localRepoPath, "remote-only.txt")));
        Assert.Equal("local dirty content", File.ReadAllText(Path.Join(localRepoPath, "local-only.txt")));
    }

    [Fact]
    public void PullRemoteChanges_DirtyAndOnlyBehind_ReturnsCheckoutConflictWhenFastForwardWouldOverwrite()
    {
        string repoName = TestDataHelper.GenerateTestRepoName();
        AltinnAuthenticatedRepoEditingContext authenticatedContext = CreateTrackedRepositoryForPull(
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

        RepoStatus status = _sourceControlService.PullRemoteChanges(authenticatedContext);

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
    public void PullRemoteChanges_DirtyAndDiverged_ReturnsCheckoutConflictWithoutChangingAnything()
    {
        string repoName = TestDataHelper.GenerateTestRepoName();
        AltinnAuthenticatedRepoEditingContext authenticatedContext = CreateTrackedRepositoryForPull(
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

        RepoStatus status = _sourceControlService.PullRemoteChanges(authenticatedContext);

        Assert.Equal(DesignerRepositoryStatus.CheckoutConflict, status.RepositoryStatus);
        using Repository localRepoAfterPull = new(localRepoPath);
        Assert.Equal(headBeforePull, localRepoAfterPull.Head.Tip.Sha);
        Assert.False(File.Exists(Path.Join(localRepoPath, "remote-only.txt")));
        Assert.Equal("dirty change", File.ReadAllText(Path.Join(localRepoPath, "local-only.txt")));
    }

    [Fact]
    public void PullRemoteChanges_CleanAndDiverged_CombinesWithoutMergeCommit()
    {
        string repoName = TestDataHelper.GenerateTestRepoName();
        AltinnAuthenticatedRepoEditingContext authenticatedContext = CreateTrackedRepositoryForPull(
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

        RepoStatus status = _sourceControlService.PullRemoteChanges(authenticatedContext);

        Assert.Equal(DesignerRepositoryStatus.Ok, status.RepositoryStatus);
        using Repository localRepoAfterPull = new(localRepoPath);
        Assert.NotEqual(localCommitSha, localRepoAfterPull.Head.Tip.Sha);
        Assert.Single(localRepoAfterPull.Head.Tip.Parents);
        Assert.Equal(remoteCommitSha, localRepoAfterPull.Head.Tip.Parents.Single().Sha);
    }

    [Fact]
    public void PullRemoteChanges_CleanAndDivergedWithConflicts_LeavesConflictsInWorkingDirectory()
    {
        string repoName = TestDataHelper.GenerateTestRepoName();
        AltinnAuthenticatedRepoEditingContext authenticatedContext = CreateTrackedRepositoryForPull(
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

        RepoStatus status = _sourceControlService.PullRemoteChanges(authenticatedContext);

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

        Assert.Equal(
            DesignerRepositoryStatus.MergeConflict,
            _sourceControlService.RepositoryStatus(authenticatedContext).RepositoryStatus
        );
        Assert.Equal(
            DesignerRepositoryStatus.MergeConflict,
            _sourceControlService.PullRemoteChanges(authenticatedContext).RepositoryStatus
        );
    }

    [Fact]
    public void PullRemoteChanges_CleanAndDivergedWithLocalStudioCommit_KeepsTheStudioAuthor()
    {
        string repoName = TestDataHelper.GenerateTestRepoName();
        AltinnAuthenticatedRepoEditingContext authenticatedContext = CreateTrackedRepositoryForPull(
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

        RepoStatus status = _sourceControlService.PullRemoteChanges(authenticatedContext);

        Assert.Equal(DesignerRepositoryStatus.Ok, status.RepositoryStatus);
        using Repository localRepoAfterPull = new(localRepoPath);
        Assert.NotEqual(localCommitSha, localRepoAfterPull.Head.Tip.Sha);
        Assert.Equal("local studio update", localRepoAfterPull.Head.Tip.MessageShort);
        Assert.Equal($"{_developer}@{General.StudioCommitEmailDomain}", localRepoAfterPull.Head.Tip.Author.Email);
    }

    [Fact]
    public void PullRemoteChanges_WhenALockStopsTheBranchMove_SharingCombinesAgain()
    {
        string repoName = TestDataHelper.GenerateTestRepoName();
        AltinnAuthenticatedRepoEditingContext authenticatedContext = CreateTrackedRepositoryForPull(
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

        Assert.ThrowsAny<LibGit2SharpException>(() => _sourceControlService.PullRemoteChanges(authenticatedContext));

        // The merge has ended, and its files are left as uncommitted changes.
        File.Delete(lockPath);
        using (Repository localRepo = new(localRepoPath))
        {
            Assert.Equal(localCommitSha, localRepo.Head.Tip.Sha);
            Assert.Equal(CurrentOperation.None, localRepo.Info.CurrentOperation);
            Assert.True(localRepo.RetrieveStatus(new StatusOptions()).IsDirty);
        }

        Assert.Throws<NonFastForwardException>(() =>
            _sourceControlService.PushChangesForRepository(authenticatedContext, new CommitInfo { Message = "share" })
        );
        CombineResult result = _sourceControlService.CombineWithRemoteBranch(
            authenticatedContext,
            General.DefaultBranch
        );

        Assert.False(result.HasConflicts);
        using Repository sharedRepo = new(localRepoPath);
        Assert.Equal(remoteTipSha, Assert.Single(sharedRepo.Head.Tip.Parents).Sha);
        Assert.Equal(CurrentOperation.None, sharedRepo.Info.CurrentOperation);
        Assert.False(sharedRepo.RetrieveStatus(new StatusOptions()).IsDirty);
        Assert.Equal(remoteContent, File.ReadAllText(Path.Join(localRepoPath, "test.txt")));
        Assert.True(File.Exists(Path.Join(localRepoPath, "local-only.txt")));
    }

    [Fact]
    public void CombineWithRemoteBranch_WhenAnUncommittedFolderReplacesAChangedFile_KeepsTheFolder()
    {
        string repoName = TestDataHelper.GenerateTestRepoName();
        AltinnAuthenticatedRepoEditingContext authenticatedContext = CreateTrackedRepositoryForPull(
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

        Assert.Throws<CheckoutConflictException>(() =>
            _sourceControlService.CombineWithRemoteBranch(authenticatedContext, General.DefaultBranch)
        );

        using Repository localRepo = new(localRepoPath);
        Assert.Equal(localCommitSha, localRepo.Head.Tip.Sha);
        Assert.Equal("user content", File.ReadAllText(Path.Join(localRepoPath, "test.txt", "user.txt")));
    }

    [Fact]
    public void CombineWithRemoteBranch_WithAnUncommittedFileOutOfTheWay_KeepsItUncommitted()
    {
        string repoName = TestDataHelper.GenerateTestRepoName();
        AltinnAuthenticatedRepoEditingContext authenticatedContext = CreateTrackedRepositoryForPull(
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

        CombineResult result = _sourceControlService.CombineWithRemoteBranch(
            authenticatedContext,
            General.DefaultBranch
        );

        Assert.False(result.HasConflicts);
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
    public void PullRemoteChanges_WithALocalCommitMessageThatIsNotUtf8_MergesAndKeepsTheCommit()
    {
        string repoName = TestDataHelper.GenerateTestRepoName();
        AltinnAuthenticatedRepoEditingContext authenticatedContext = CreateTrackedRepositoryForPull(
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

        RepoStatus status = _sourceControlService.PullRemoteChanges(authenticatedContext);

        Assert.Equal(DesignerRepositoryStatus.Ok, status.RepositoryStatus);
        using Repository pulledRepo = new(localRepoPath);
        Assert.Contains(localCommitSha, pulledRepo.Head.Tip.Parents.Select(parent => parent.Sha));
        Assert.Equal(CurrentOperation.None, pulledRepo.Info.CurrentOperation);
        Assert.True(File.Exists(Path.Join(localRepoPath, "remote-only.txt")));
    }

    [Fact]
    public void CombineWithRemoteBranch_WithSeveralLocalCommits_CombinesThemOnTopOfTheRemoteBranch()
    {
        string repoName = TestDataHelper.GenerateTestRepoName();
        AltinnAuthenticatedRepoEditingContext authenticatedContext = CreateTrackedRepositoryForPull(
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

        CombineResult result = _sourceControlService.CombineWithRemoteBranch(
            authenticatedContext,
            General.DefaultBranch
        );

        Assert.False(result.HasConflicts);
        using Repository localRepo = new(localRepoPath);
        Assert.Equal(remoteCommitSha, Assert.Single(localRepo.Head.Tip.Parents).Sha);
        Assert.Equal("first local update\n\nsecond local update\n", localRepo.Head.Tip.Message);
        Assert.True(File.Exists(Path.Join(localRepoPath, "first.txt")));
        Assert.True(File.Exists(Path.Join(localRepoPath, "second.txt")));
        Assert.True(File.Exists(Path.Join(localRepoPath, "remote-only.txt")));
    }

    [Fact]
    public void CombineWithRemoteBranch_ForABranchThatIsNotCheckedOut_Throws()
    {
        string repoName = TestDataHelper.GenerateTestRepoName();
        AltinnAuthenticatedRepoEditingContext authenticatedContext = CreateTrackedRepositoryForPull(
            repoName,
            out string localRepoPath,
            out string collaboratorRepoPath
        );
        using (Repository collaboratorRepo = new(collaboratorRepoPath))
        {
            collaboratorRepo.Network.Push(
                collaboratorRepo.Network.Remotes["origin"],
                $"refs/heads/{General.DefaultBranch}:refs/heads/other",
                new PushOptions()
            );
        }

        Assert.Throws<InvalidOperationException>(() =>
            _sourceControlService.CombineWithRemoteBranch(authenticatedContext, "other")
        );
    }

    [Fact]
    public void PushChangesForRepository_WhenAheadWithNothingUncommitted_PushesTheCommits()
    {
        string repoName = TestDataHelper.GenerateTestRepoName();
        AltinnAuthenticatedRepoEditingContext authenticatedContext = CreateTrackedRepositoryForPull(
            repoName,
            out string localRepoPath,
            out string collaboratorRepoPath
        );
        string localCommitSha = CommitLocalChange(localRepoPath, "local-only.txt", "local content", "local update");

        _sourceControlService.PushChangesForRepository(authenticatedContext, new CommitInfo { Message = "share" });

        using Repository collaboratorRepo = new(collaboratorRepoPath);
        Commands.Fetch(collaboratorRepo, "origin", [], new FetchOptions(), null);
        Assert.Equal(localCommitSha, collaboratorRepo.Branches[$"origin/{General.DefaultBranch}"].Tip.Sha);
    }

    [Fact]
    public void PushChangesForRepository_WhenTheRemoteRefusesThePush_Throws()
    {
        AltinnAuthenticatedRepoEditingContext authenticatedContext = CreateTrackedRepositoryForPull(
            TestDataHelper.GenerateTestRepoName(),
            out string localRepoPath,
            out _
        );
        string remotePath = LockRemoteBranch(localRepoPath, General.DefaultBranch);
        File.WriteAllText(Path.Join(localRepoPath, "local.txt"), "local change");

        Assert.Throws<PushRefusedException>(() =>
            _sourceControlService.PushChangesForRepository(authenticatedContext, new CommitInfo { Message = "change" })
        );

        // The commit stays, and the next share pushes it.
        File.Delete(Path.Join(remotePath, "refs", "heads", $"{General.DefaultBranch}.lock"));
        _sourceControlService.PushChangesForRepository(authenticatedContext, new CommitInfo { Message = "retry" });
        using Repository remoteRepo = new(remotePath);
        Assert.Equal("change", remoteRepo.Branches[General.DefaultBranch].Tip.MessageShort);
    }

    [Fact]
    public void DeleteRemoteBranchIfExists_WhenTheRemoteRefuses_Throws()
    {
        AltinnAuthenticatedRepoEditingContext authenticatedContext = CreateTrackedRepositoryForPull(
            TestDataHelper.GenerateTestRepoName(),
            out string localRepoPath,
            out string collaboratorRepoPath
        );
        PushNewBranch(collaboratorRepoPath, "feature", "feature.txt");
        LockRemoteBranch(localRepoPath, "feature");

        Assert.Throws<PushRefusedException>(() =>
            _sourceControlService.DeleteRemoteBranchIfExists(authenticatedContext, "feature")
        );
    }

    [Fact]
    public void DeleteRemoteBranchIfExists_WhenTheBranchIsAlreadyDeletedOnTheRemote_DoesNothing()
    {
        AltinnAuthenticatedRepoEditingContext authenticatedContext = CreateTrackedRepositoryForPull(
            TestDataHelper.GenerateTestRepoName(),
            out string localRepoPath,
            out string collaboratorRepoPath
        );
        PushNewBranch(collaboratorRepoPath, "feature", "feature.txt");
        _sourceControlService.FetchRemoteChanges(authenticatedContext);
        using (Repository remoteRepo = new(GetRemotePath(localRepoPath)))
        {
            remoteRepo.Branches.Remove("feature");
        }

        _sourceControlService.DeleteRemoteBranchIfExists(authenticatedContext, "feature");

        using Repository localRepo = new(localRepoPath);
        Assert.Null(localRepo.Branches["origin/feature"]);
    }

    [Fact]
    public void CheckoutBranchWithValidation_WhenAnotherRemoteBranchEndsInTheSameName_ChecksOutTheRightOne()
    {
        AltinnAuthenticatedRepoEditingContext authenticatedContext = CreateTrackedRepositoryForPull(
            TestDataHelper.GenerateTestRepoName(),
            out string localRepoPath,
            out string collaboratorRepoPath
        );
        PushNewBranch(collaboratorRepoPath, "develop/test", "develop-test.txt");
        PushNewBranch(collaboratorRepoPath, "test", "test-branch.txt");

        RepoStatus status = _sourceControlService.CheckoutBranchWithValidation(authenticatedContext, "test");

        Assert.Equal("test", status.CurrentBranch);
        Assert.True(File.Exists(Path.Join(localRepoPath, "test-branch.txt")));
        Assert.False(File.Exists(Path.Join(localRepoPath, "develop-test.txt")));
        using Repository localRepo = new(localRepoPath);
        Assert.Equal("refs/remotes/origin/test", localRepo.Head.TrackedBranch.CanonicalName);
    }

    [Fact]
    public void CheckoutBranchWithValidation_WithAnIgnoredFile_ChecksOutTheBranch()
    {
        AltinnAuthenticatedRepoEditingContext authenticatedContext = CreateTrackedRepositoryForPull(
            TestDataHelper.GenerateTestRepoName(),
            out string localRepoPath,
            out string collaboratorRepoPath
        );
        CommitAndPushChange(collaboratorRepoPath, ".gitignore", "*.log\n", "ignore logs");
        PushNewBranch(collaboratorRepoPath, "feature", "feature.txt");
        _sourceControlService.PullRemoteChanges(authenticatedContext);
        File.WriteAllText(Path.Join(localRepoPath, "app.log"), "ignored");

        RepoStatus status = _sourceControlService.CheckoutBranchWithValidation(authenticatedContext, "feature");

        Assert.Equal("feature", status.CurrentBranch);
        Assert.True(File.Exists(Path.Join(localRepoPath, "app.log")));
    }

    [Fact]
    public void CheckoutBranchWithValidation_WithUncommittedChanges_Throws()
    {
        AltinnAuthenticatedRepoEditingContext authenticatedContext = CreateTrackedRepositoryForPull(
            TestDataHelper.GenerateTestRepoName(),
            out string localRepoPath,
            out string collaboratorRepoPath
        );
        PushNewBranch(collaboratorRepoPath, "feature", "feature.txt");
        File.WriteAllText(Path.Join(localRepoPath, "local.txt"), "local change");

        UncommittedChangesException exception = Assert.Throws<UncommittedChangesException>(() =>
            _sourceControlService.CheckoutBranchWithValidation(authenticatedContext, "feature")
        );

        Assert.Equal("local.txt", Assert.Single(exception.ErrorDetails.UncommittedFiles).FilePath);
    }

    [Fact]
    public void PullRemoteChanges_RepoInitializedFromEmptyRemote_PullsRemoteChanges()
    {
        string repoName = TestDataHelper.GenerateTestRepoName();
        AltinnAuthenticatedRepoEditingContext authenticatedContext = CreateRepositoryFromEmptyRemote(
            repoName,
            out string localRepoPath,
            out string collaboratorRepoPath
        );

        CommitAndPushChange(collaboratorRepoPath, "remote-only.txt", "remote content", "remote update");

        RepoStatus status = _sourceControlService.PullRemoteChanges(authenticatedContext);

        Assert.Equal(DesignerRepositoryStatus.Ok, status.RepositoryStatus);
        Assert.True(File.Exists(Path.Join(localRepoPath, "remote-only.txt")));
    }

    [Theory]
    [InlineData("develop", "develop/test", false)]
    [InlineData("develop/test", "develop", false)]
    [InlineData("develop", "develop/test", true)]
    [InlineData("develop/test", "develop", true)]
    public void PullRemoteChanges_WhenARemoteBranchIsReplacedByOneNestedUnderOrAboveIt_PullsRemoteChanges(
        string replacedBranch,
        string replacementBranch,
        bool packedRefs
    )
    {
        string repoName = TestDataHelper.GenerateTestRepoName();
        AltinnAuthenticatedRepoEditingContext authenticatedContext = CreateTrackedRepositoryForPull(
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
        _sourceControlService.FetchRemoteChanges(authenticatedContext);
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

        RepoStatus status = _sourceControlService.PullRemoteChanges(authenticatedContext);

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
    public void FetchRemoteChanges_WhenTheRemoteCannotBeReached_KeepsTheTrackingRefs()
    {
        string repoName = TestDataHelper.GenerateTestRepoName();
        AltinnAuthenticatedRepoEditingContext authenticatedContext = CreateTrackedRepositoryForPull(
            repoName,
            out string localRepoPath,
            out _
        );
        using (Repository localRepo = new(localRepoPath))
        {
            localRepo.Network.Remotes.Update("origin", r => r.Url = $"{localRepo.Network.Remotes["origin"].Url}-moved");
        }

        Assert.Throws<LibGit2SharpException>(() => _sourceControlService.FetchRemoteChanges(authenticatedContext));

        using Repository repo = new(localRepoPath);
        Assert.NotNull(repo.Branches[$"origin/{General.DefaultBranch}"]);
    }

    [Fact]
    public void FetchRemoteChanges_WhenATrackingRefIsLocked_KeepsTheTrackingRefs()
    {
        string repoName = TestDataHelper.GenerateTestRepoName();
        AltinnAuthenticatedRepoEditingContext authenticatedContext = CreateTrackedRepositoryForPull(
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
        _sourceControlService.FetchRemoteChanges(authenticatedContext);
        CommitAndPushChange(collaboratorRepoPath, "remote-only.txt", "remote content", "remote update");
        File.WriteAllText(
            Path.Join(localRepoPath, ".git", "refs", "remotes", "origin", $"{General.DefaultBranch}.lock"),
            string.Empty
        );

        Assert.ThrowsAny<LibGit2SharpException>(() => _sourceControlService.FetchRemoteChanges(authenticatedContext));

        using Repository repo = new(localRepoPath);
        Assert.NotNull(repo.Branches[$"origin/{General.DefaultBranch}"]);
        Assert.NotNull(repo.Branches["origin/aaa-other"]);
    }

    [Fact]
    public void ResetToRemoteBranch_DiscardsLocalWork_AndMatchesTheRemoteBranch()
    {
        string repoName = TestDataHelper.GenerateTestRepoName();
        AltinnAuthenticatedRepoEditingContext authenticatedContext = CreateTrackedRepositoryForPull(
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

        _sourceControlService.ResetToRemoteBranch(authenticatedContext, General.DefaultBranch, localRepoPath);

        using Repository repo = new(localRepoPath);
        Assert.Equal(General.DefaultBranch, repo.Head.FriendlyName);
        Assert.Equal(remoteSha, repo.Head.Tip.Sha);
        Assert.False(repo.RetrieveStatus().IsDirty);
        Assert.True(File.Exists(Path.Join(localRepoPath, "remote-only.txt")));
        Assert.False(File.Exists(Path.Join(localRepoPath, "local-commit.txt")));
        Assert.False(File.Exists(Path.Join(localRepoPath, "untracked.txt")));
    }

    [Fact]
    public void ResetToRemoteBranch_WhenTheRemoteHasNoSuchBranch_Throws()
    {
        string repoName = TestDataHelper.GenerateTestRepoName();
        AltinnAuthenticatedRepoEditingContext authenticatedContext = CreateTrackedRepositoryForPull(
            repoName,
            out string localRepoPath,
            out _
        );

        Assert.Throws<BranchNotFoundException>(() =>
            _sourceControlService.ResetToRemoteBranch(authenticatedContext, "missing", localRepoPath)
        );
    }

    [Fact]
    public void ResetToRemoteBranch_WhenTheRemoteDeletedTheBranch_Throws()
    {
        string repoName = TestDataHelper.GenerateTestRepoName();
        AltinnAuthenticatedRepoEditingContext authenticatedContext = CreateTrackedRepositoryForPull(
            repoName,
            out string localRepoPath,
            out string collaboratorRepoPath
        );
        using (Repository collaboratorRepo = new(collaboratorRepoPath))
        {
            collaboratorRepo.CreateBranch("release");
            collaboratorRepo.Network.Push(
                collaboratorRepo.Network.Remotes["origin"],
                "refs/heads/release",
                new PushOptions()
            );
        }
        _sourceControlService.ResetToRemoteBranch(authenticatedContext, "release", localRepoPath);
        using (Repository collaboratorRepo = new(collaboratorRepoPath))
        {
            collaboratorRepo.Network.Push(
                collaboratorRepo.Network.Remotes["origin"],
                ":refs/heads/release",
                new PushOptions()
            );
        }

        Assert.Throws<BranchNotFoundException>(() =>
            _sourceControlService.ResetToRemoteBranch(authenticatedContext, "release", localRepoPath)
        );
        using Repository localRepo = new(localRepoPath);
        Assert.Null(localRepo.Branches["origin/release"]);
    }

    [Fact]
    public void ResetToRemoteBranch_RemovesIgnoredFiles()
    {
        string repoName = TestDataHelper.GenerateTestRepoName();
        AltinnAuthenticatedRepoEditingContext authenticatedContext = CreateTrackedRepositoryForPull(
            repoName,
            out string localRepoPath,
            out _
        );
        WriteFile(localRepoPath, ".gitignore", "stale.yaml\nignored-folder/\n");
        WriteFile(localRepoPath, "stale.yaml", "stale manifest");
        WriteFile(localRepoPath, "ignored-folder/manifest.yaml", "stale manifest");

        _sourceControlService.ResetToRemoteBranch(authenticatedContext, General.DefaultBranch, localRepoPath);

        Assert.False(File.Exists(Path.Join(localRepoPath, ".gitignore")));
        Assert.False(File.Exists(Path.Join(localRepoPath, "stale.yaml")));
        Assert.False(File.Exists(Path.Join(localRepoPath, "ignored-folder", "manifest.yaml")));
        Assert.True(File.Exists(Path.Join(localRepoPath, "test.txt")));
    }

    [Fact]
    public void ResetToRemoteBranch_RemovesIgnoredFilesInAnIgnoredFolderWithTrackedFiles()
    {
        string repoName = TestDataHelper.GenerateTestRepoName();
        AltinnAuthenticatedRepoEditingContext authenticatedContext = CreateTrackedRepositoryForPull(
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
        _sourceControlService.ResetToRemoteBranch(authenticatedContext, General.DefaultBranch, localRepoPath);
        WriteFile(localRepoPath, "apps/stale.yaml", "stale manifest");

        _sourceControlService.ResetToRemoteBranch(authenticatedContext, General.DefaultBranch, localRepoPath);

        Assert.False(File.Exists(Path.Join(localRepoPath, "apps", "stale.yaml")));
        Assert.True(File.Exists(Path.Join(localRepoPath, "apps", "tracked.yaml")));
    }

    [Fact]
    public void ResetToRemoteBranch_ThenCommitAndPush_BuildsOnTheRemoteTipWithOnlyTheNewChange()
    {
        string repoName = TestDataHelper.GenerateTestRepoName();
        AltinnAuthenticatedRepoEditingContext authenticatedContext = CreateTrackedRepositoryForPull(
            repoName,
            out string localRepoPath,
            out string collaboratorRepoPath
        );
        CommitLocalChange(localRepoPath, "failed-push.txt", "never pushed", "failed push");
        WriteFile(localRepoPath, "leftover.txt", "leftover");
        string remoteSha = CommitAndPushChange(collaboratorRepoPath, "remote-only.txt", "remote content", "remote");

        _sourceControlService.ResetToRemoteBranch(authenticatedContext, General.DefaultBranch, localRepoPath);
        WriteFile(localRepoPath, "new.txt", "new content");
        _sourceControlService.CommitAndPushChanges(
            authenticatedContext,
            General.DefaultBranch,
            localRepoPath,
            "deploy"
        );

        using Repository remoteRepo = new($"{TestDataHelper.GetTestDataRemoteRepository(_org, repoName)}.git");
        LibGit2Sharp.Commit pushed = remoteRepo.Branches[General.DefaultBranch].Tip;
        Assert.Equal(remoteSha, Assert.Single(pushed.Parents).Sha);
        Assert.Equal(
            ["new.txt", "remote-only.txt", "test.txt"],
            pushed.Tree.Select(entry => entry.Path).Order().ToArray()
        );
    }

    [Fact]
    public void ResetToRemoteBranch_WhenTheCloneTracksAnotherServer_FetchesFromTheConfiguredRemote()
    {
        string repoName = TestDataHelper.GenerateTestRepoName();
        AltinnAuthenticatedRepoEditingContext authenticatedContext = CreateTrackedRepositoryForPull(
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

        _sourceControlService.ResetToRemoteBranch(authenticatedContext, General.DefaultBranch, localRepoPath);

        using Repository repo = new(localRepoPath);
        Assert.Equal(remoteSha, repo.Head.Tip.Sha);
        Assert.False(File.Exists(Path.Join(localRepoPath, "other-server-only.txt")));
        string expectedUrl = _settings.RepositoryBaseURL + $"{_org}/{repoName}.git";
        Assert.Equal(expectedUrl, repo.Network.Remotes["origin"].Url);
        Assert.Equal(expectedUrl, repo.Network.Remotes["origin"].PushUrl);
    }

    private static HttpContext GetHttpContextForTestUser(string userName)
    {
        List<Claim> claims = new();
        claims.Add(new Claim(ClaimTypes.Name, userName));
        ClaimsIdentity identity = new("TestUserLogin");
        identity.AddClaims(claims);

        ClaimsPrincipal principal = new(identity);
        HttpContext c = new DefaultHttpContext();
        c.Request.HttpContext.User = principal;

        return c;
    }

    private static SourceControlService GetServiceForTest(string developer, Mock<IGiteaClient> giteaMock = null)
    {
        HttpContext ctx = GetHttpContextForTestUser(developer);

        Mock<IHttpContextAccessor> httpContextAccessorMock = new();
        httpContextAccessorMock.Setup(s => s.HttpContext).Returns(ctx);

        giteaMock ??= new Mock<IGiteaClient>();

        string unitTestFolder = Path.GetDirectoryName(
            new Uri(typeof(RepositoryServiceTests).Assembly.Location).LocalPath
        );
        var repoSettings = new ServiceRepositorySettings()
        {
            RepositoryLocation =
                Path.Combine(unitTestFolder, "..", "..", "..", "_TestData", "Repositories")
                + Path.DirectorySeparatorChar,
        };

        SourceControlService service = new(
            repoSettings,
            giteaMock.Object,
            new Mock<IGitServerAuthHeadersProvider>().Object
        );

        return service;
    }

    [Fact]
    public void RepositoryStatus_ReportsWhatLibGit2SharpReports()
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
        RepoStatus status = _sourceControlService.RepositoryStatus(context);

        // Assert
        Assert.Equal(8, expected.Count);
        Assert.Equal(expected, Statuses(status.ContentStatus.Select(item => (item.FilePath, (int)item.FileStatus))));
    }

    [Fact]
    public void RepositoryStatus_WithStaleStatDataInTheIndex_SavesItOnce()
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
        RepoStatus first = _sourceControlService.RepositoryStatus(context);
        byte[] indexAfterFirst = File.ReadAllBytes(indexPath);
        DateTime indexWrittenAfterFirst = File.GetLastWriteTimeUtc(indexPath);
        RepoStatus second = _sourceControlService.RepositoryStatus(context);

        // Assert
        Assert.Empty(first.ContentStatus);
        Assert.Empty(second.ContentStatus);
        Assert.NotEqual(indexBefore, indexAfterFirst);
        Assert.Equal(indexWrittenAfterFirst, File.GetLastWriteTimeUtc(indexPath));
    }

    [Fact]
    public void RepositoryStatus_DuringAConflictedMerge_SavesStatDataAndKeepsTheConflict()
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
        RepoStatus status = _sourceControlService.RepositoryStatus(context);

        // Assert
        Assert.True(status.HasMergeConflict);
        Assert.Equal(expected, Statuses(status.ContentStatus.Select(item => (item.FilePath, (int)item.FileStatus))));
        Assert.NotEqual(indexBefore, File.ReadAllBytes(indexPath));
        using Repository after = new(_repoDir);
        Assert.Equal("conflicted.txt", Assert.Single(after.Index.Conflicts).Ours.Path);
        Assert.Equal(CurrentOperation.Merge, after.Info.CurrentOperation);
    }

    [Fact]
    public void RepositoryStatus_WhenTheIndexIsLocked_ReportsWithoutChangingTheIndex()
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
        RepoStatus status = _sourceControlService.RepositoryStatus(context);

        // Assert
        RepositoryContent content = Assert.Single(status.ContentStatus);
        Assert.Equal("untracked.txt", content.FilePath);
        Assert.Equal(indexBefore, File.ReadAllBytes(indexPath));
        Assert.True(File.Exists(indexPath + ".lock"));
    }

    private static List<(string, int)> Statuses(IEnumerable<(string, int)> statuses) =>
        statuses.OrderBy(status => status.Item1, StringComparer.Ordinal).ToList();

    [Fact]
    public void RepositoryStatus_WithAnotherBranchAhead_CountsTheCheckedOutBranch()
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
        RepoStatus status = _sourceControlService.RepositoryStatus(context);

        // Assert
        Assert.Equal(General.DefaultBranch, status.CurrentBranch);
        Assert.Equal(0, status.AheadBy);
        Assert.Equal(0, status.BehindBy);
    }

    [Fact]
    public void GetTopLevelFolderHistory_ReturnsFirstAuthorAndLastChangePerFolder()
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
        Dictionary<string, FolderHistory> history = _sourceControlService.GetTopLevelFolderHistory(context);

        // Assert
        Assert.Equal(2, history.Count);
        Assert.Equal(new FolderHistory("alice", HistoryTime(3)), history["first"]);
        Assert.Equal(new FolderHistory("bob", HistoryTime(2)), history["second"]);
    }

    [Fact]
    public void GetTopLevelFolderHistory_IgnoresCommitsThatAreNotOnTheRemoteDefaultBranch()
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
        Dictionary<string, FolderHistory> history = _sourceControlService.GetTopLevelFolderHistory(context);

        // Assert
        Assert.Equal(new FolderHistory("alice", HistoryTime(1)), Assert.Single(history).Value);
    }

    [Fact]
    public void GetTopLevelFolderHistory_AttributesMergedChangesToTheCommitsThatMadeThem()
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
        Dictionary<string, FolderHistory> history = _sourceControlService.GetTopLevelFolderHistory(context);

        // Assert
        Assert.Equal(new FolderHistory("alice", HistoryTime(3)), history["first"]);
        Assert.Equal(new FolderHistory("alice", HistoryTime(2)), history["second"]);
    }

    [Fact]
    public void GetTopLevelFolderHistory_SkipsChangesAMergeDiscardedAndCountsMergesThatChangedAFolder()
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
        Dictionary<string, FolderHistory> history = _sourceControlService.GetTopLevelFolderHistory(context);

        // Assert
        Assert.Equal(new FolderHistory("alice", HistoryTime(1)), history["first"]);
        Assert.Equal(new FolderHistory("alice", HistoryTime(4)), history["second"]);
        Assert.Equal(new FolderHistory("carol", HistoryTime(3)), history["third"]);
    }

    [Fact]
    public void GetTopLevelFolderHistory_CancelledToken_ThrowsOperationCanceledException()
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
            _sourceControlService.GetTopLevelFolderHistory(context, new CancellationToken(canceled: true))
        );
    }

    [Fact]
    public void GetTopLevelFolderHistory_WithoutRemoteDefaultBranch_ReturnsEmpty()
    {
        // Arrange
        AltinnRepoEditingContext context = CreateEmptyTestRepository();
        using (Repository repo = new(_repoDir))
        {
            CommitFiles(repo, "alice", HistoryTime(1), "first/first_resource.json");
        }

        // Act
        Dictionary<string, FolderHistory> history = _sourceControlService.GetTopLevelFolderHistory(context);

        // Assert
        Assert.Empty(history);
    }

    [Fact]
    public void GetTopLevelFolderHistory_FolderIsNotAGitRepository_ReturnsEmpty()
    {
        // Arrange
        Setup();
        string repoName = TestDataHelper.GenerateTestRepoName();
        _repoDir = TestDataHelper.GetTestDataRepositoryDirectory(_org, repoName, _developer);
        Directory.CreateDirectory(Path.Join(_repoDir, "first"));
        AltinnRepoEditingContext context = AltinnRepoEditingContext.FromOrgRepoDeveloper(_org, repoName, _developer);

        // Act
        Dictionary<string, FolderHistory> history = _sourceControlService.GetTopLevelFolderHistory(context);

        // Assert
        Assert.Empty(history);
    }

    private static DateTimeOffset HistoryTime(int hour) => new(2026, 1, 1, hour, 0, 0, TimeSpan.Zero);

    private AltinnRepoEditingContext CreateEmptyTestRepository()
    {
        Setup();
        string repoName = TestDataHelper.GenerateTestRepoName();
        _repoDir = TestDataHelper.GetTestDataRepositoryDirectory(_org, repoName, _developer);
        Directory.CreateDirectory(_repoDir);
        Repository.Init(_repoDir);
        // Independent of the machine's init.defaultBranch setting.
        File.WriteAllText(Path.Join(_repoDir, ".git", "HEAD"), $"ref: refs/heads/{General.DefaultBranch}\n");

        return AltinnRepoEditingContext.FromOrgRepoDeveloper(_org, repoName, _developer);
    }

    private void CommitFiles(Repository repo, string author, DateTimeOffset when, params string[] relativePaths)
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

    private static void SetRemoteDefaultBranch(Repository repo, LibGit2Sharp.Commit commit)
    {
        repo.Refs.Add($"refs/remotes/origin/{General.DefaultBranch}", commit.Id, allowOverwrite: true);
    }

    private AltinnRepoEditingContext CreateTestRepository(string repoName, string additionalBranch = null)
    {
        Setup();
        var editingContext = AltinnRepoEditingContext.FromOrgRepoDeveloper(_org, repoName, _developer);
        _repoDir = TestDataHelper.GetTestDataRepositoryDirectory(_org, repoName, _developer);
        Directory.CreateDirectory(_repoDir);

        Repository.Init(_repoDir);

        using var repo = new Repository(_repoDir);

        string testFile = Path.Join(_repoDir, "test.txt");
        File.WriteAllText(testFile, "Initial content");

        Commands.Stage(repo, "test.txt");
        var signature = new LibGit2Sharp.Signature(_developer, $"{_developer}@test.com", DateTimeOffset.Now);
        repo.Commit("Initial commit", signature, signature);
        EnsureServiceDefaultBranch(repo);

        // Create additional branch if specified
        if (!string.IsNullOrEmpty(additionalBranch))
        {
            repo.CreateBranch(additionalBranch);
        }

        return editingContext;
    }

    private AltinnAuthenticatedRepoEditingContext CreateTrackedRepositoryForPull(
        string repoName,
        out string localRepoPath,
        out string collaboratorRepoPath
    )
    {
        Setup();
        _settings.RepositoryBaseURL = new Uri(
            TestDataHelper.GetTestDataRemoteRepositoryRootDirectory() + Path.DirectorySeparatorChar
        ).AbsoluteUri;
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
            EnsureServiceDefaultBranch(seedRepo);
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

    private AltinnAuthenticatedRepoEditingContext CreateRepositoryFromEmptyRemote(
        string repoName,
        out string localRepoPath,
        out string collaboratorRepoPath
    )
    {
        Setup();
        _settings.RepositoryBaseURL = new Uri(
            TestDataHelper.GetTestDataRemoteRepositoryRootDirectory() + Path.DirectorySeparatorChar
        ).AbsoluteUri;
        AltinnRepoEditingContext editingContext = AltinnRepoEditingContext.FromOrgRepoDeveloper(
            _org,
            repoName,
            _developer
        );

        localRepoPath = TestDataHelper.GetTestDataRepositoryDirectory(_org, repoName, _developer);
        string remoteRepoPath = $"{TestDataHelper.GetTestDataRemoteRepository(_org, repoName)}.git";
        collaboratorRepoPath = $"{remoteRepoPath}-collaborator";

        _repoDir = localRepoPath;
        TrackDirectory(remoteRepoPath);
        TrackDirectory(collaboratorRepoPath);

        Directory.CreateDirectory(Path.GetDirectoryName(remoteRepoPath)!);
        Directory.CreateDirectory(Path.GetDirectoryName(localRepoPath)!);
        Repository.Init(remoteRepoPath, true);
        using (Repository remoteRepo = new(remoteRepoPath))
        {
            remoteRepo.Refs.UpdateTarget("HEAD", $"refs/heads/{General.DefaultBranch}");
        }
        Repository.Clone(remoteRepoPath, localRepoPath);

        AltinnAuthenticatedRepoEditingContext authenticatedContext =
            AltinnAuthenticatedRepoEditingContext.FromEditingContext(editingContext, "dummytoken");

        File.WriteAllText(Path.Join(localRepoPath, "test.txt"), "initial content");
        _sourceControlService.PushChangesForRepository(
            authenticatedContext,
            new CommitInfo { Message = "initial commit" }
        );

        Repository.Clone(remoteRepoPath, collaboratorRepoPath);
        return authenticatedContext;
    }

    private string CommitAndPushChange(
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

    private string CommitLocalChange(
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

    private static string GetRemotePath(string repoPath)
    {
        using Repository repo = new(repoPath);
        return new Uri(repo.Network.Remotes["origin"].Url).LocalPath;
    }

    /// <summary>
    /// Makes the remote refuse to change the branch, as Gitea does for a protected branch: the push itself completes
    /// and the refusal is in its report.
    /// </summary>
    private static string LockRemoteBranch(string repoPath, string branchName)
    {
        string remotePath = GetRemotePath(repoPath);
        File.WriteAllText(Path.Join(remotePath, "refs", "heads", $"{branchName}.lock"), string.Empty);
        return remotePath;
    }

    private void PushNewBranch(string repoPath, string branchName, string filePath)
    {
        using Repository repo = new(repoPath);
        Branch branch = repo.CreateBranch(branchName, repo.Branches[General.DefaultBranch].Tip);
        Commands.Checkout(repo, branch);
        CommitLocalChange(repoPath, filePath, "content", $"add {filePath}");
        repo.Network.Push(repo.Network.Remotes["origin"], $"refs/heads/{branchName}", new PushOptions());
        Commands.Checkout(repo, General.DefaultBranch);
    }

    private static void WriteFile(string repoPath, string filePath, string content)
    {
        string fullPath = Path.Join(repoPath, filePath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath));
        File.WriteAllText(fullPath, content);
    }

    private void AddFileToRepo(string filename = null)
    {
        string filePath = Path.Join(_repoDir, filename ?? "new-file.txt");
        string content = "this is the content of the file.";
        File.WriteAllText(filePath, content);
    }

    private string GetHeadBranchName()
    {
        using var repo = new Repository(_repoDir);
        return repo.Head.FriendlyName;
    }

    private static void EnsureServiceDefaultBranch(Repository repo)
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

    private void TrackDirectory(string directory) => _extraDirsToCleanUp.Add(directory);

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
