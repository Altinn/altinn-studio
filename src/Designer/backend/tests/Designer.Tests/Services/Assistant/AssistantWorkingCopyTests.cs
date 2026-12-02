using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Configuration;
using Altinn.Studio.Designer.Middleware.UserRequestSynchronization.Abstractions;
using Altinn.Studio.Designer.Models;
using Altinn.Studio.Designer.Models.Assistant;
using Altinn.Studio.Designer.Services.Implementation.Assistant;
using Designer.Tests.Utils;
using LibGit2Sharp;
using Medallion.Threading;
using Microsoft.Extensions.Options;
using Moq;
using Xunit;

namespace Designer.Tests.Services.Assistant;

public class AssistantWorkingCopyTests : IDisposable
{
    private const string Org = "ttd";
    private const string Developer = "testUser";

    private readonly AltinnRepoEditingContext _editingContext;
    private readonly string _repoDir;
    private readonly Mock<ILockService> _lockServiceMock = new();
    private readonly AssistantWorkingCopy _workingCopy;

    public AssistantWorkingCopyTests()
    {
        string app = TestDataHelper.GenerateTestRepoName();
        _editingContext = AltinnRepoEditingContext.FromOrgRepoDeveloper(Org, app, Developer);
        _repoDir = TestDataHelper.GetTestDataRepositoryDirectory(Org, app, Developer);
        Directory.CreateDirectory(_repoDir);
        Repository.Init(_repoDir);
        Write(".gitignore", "bin/\n");
        Write("App/a.json", "{}");
        Write("App/old.json", "[]");
        Write("bin/kept.dll", "committed although .gitignore matches it");
        using (var repo = new Repository(_repoDir))
        {
            Commands.Stage(repo, "*", new StageOptions { IncludeIgnored = true });
            var signature = new LibGit2Sharp.Signature(Developer, $"{Developer}@test.com", DateTimeOffset.Now);
            repo.Commit("Initial commit", signature, signature);
        }

        _lockServiceMock
            .Setup(l =>
                l.AcquireRepoUserWideLockAsync(
                    It.IsAny<AltinnRepoEditingContext>(),
                    It.IsAny<TimeSpan?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(ValueTask.FromResult(Mock.Of<IDistributedSynchronizationHandle>()));
        var settings = new ServiceRepositorySettings
        {
            RepositoryLocation = TestDataHelper.GetTestDataRepositoriesRootDirectory(),
        };
        _workingCopy = new AssistantWorkingCopy(Options.Create(settings), _lockServiceMock.Object);
    }

    [Fact]
    public void ReadFiles_GivesTheBranchAndTheFilesOfTheAppWithoutGitAndIgnoredFiles()
    {
        Write("App/new.json", "{\"uncommitted\": true}");
        Write("bin/built.dll", "ignored");

        AssistantWorkingCopyFiles files = _workingCopy.ReadFiles(_editingContext)!;

        Assert.Equal(CurrentBranch(), files.Branch);
        Assert.Equal(
            [".gitignore", "App/a.json", "App/new.json", "App/old.json", "bin/kept.dll"],
            files.Files.Select(file => file.Path).Order(StringComparer.Ordinal)
        );
        Assert.Equal("{\"uncommitted\": true}"u8.ToArray(), files.Files.Single(f => f.Path == "App/new.json").Content);
    }

    [Fact]
    public void ReadFiles_GivesNothingForAnAppThatIsTooLarge()
    {
        File.WriteAllBytes(Path.Join(_repoDir, "App/large.bin"), new byte[AssistantWorkingCopy.MaxFilesBytes]);

        Assert.Null(_workingCopy.ReadFiles(_editingContext));
    }

    [Fact]
    public async Task ApplyAsync_WritesNewChangedAndDeletedFilesAndMarksTheWorkingCopy()
    {
        AssistantChangeSetOutcome outcome = await Apply(
            Change("App/a.json", "{}", "{\"a\": 1}"),
            Change("App/ui/new.json", null, "{}"),
            Change("App/old.json", "[]", null)
        );

        Assert.Equal(["App/a.json", "App/ui/new.json", "App/old.json"], outcome.AppliedFiles);
        Assert.Empty(outcome.ConflictingFiles);
        Assert.Equal("{\"a\": 1}", Read("App/a.json"));
        Assert.Equal("{}", Read("App/ui/new.json"));
        Assert.False(File.Exists(Path.Join(_repoDir, "App/old.json")));
        Assert.True(AssistantAttribution.IsMarked(Path.Join(_repoDir, ".git")));
    }

    [Fact]
    public async Task ApplyAsync_WritesNothingWhenTheDeveloperChangedAFileWhileTheAssistantWorked()
    {
        Write("App/old.json", "[1]");

        AssistantChangeSetOutcome outcome = await Apply(
            Change("App/a.json", "{}", "{\"a\": 1}"),
            Change("App/old.json", "[]", "[2]")
        );

        Assert.Empty(outcome.AppliedFiles);
        Assert.Equal(["App/old.json"], outcome.ConflictingFiles);
        Assert.Equal("{}", Read("App/a.json"));
        Assert.False(AssistantAttribution.IsMarked(Path.Join(_repoDir, ".git")));
    }

    [Fact]
    public async Task ApplyAsync_AcceptsAChangeSetThatAnotherReplicaAppliedAlready()
    {
        AssistantFileChange[] changes = [Change("App/a.json", "{}", "{\"a\": 1}"), Change("App/old.json", "[]", null)];
        await Apply(changes);

        AssistantChangeSetOutcome outcome = await Apply(changes);

        Assert.Equal(["App/a.json", "App/old.json"], outcome.AppliedFiles);
        Assert.Empty(outcome.ConflictingFiles);
    }

    [Fact]
    public async Task ApplyAsync_WritesNothingWhenTheWorkingCopyIsOnAnotherBranch()
    {
        AssistantChangeSetOutcome outcome = await _workingCopy.ApplyAsync(
            _editingContext,
            "another-branch",
            [Change("App/a.json", "{}", "{\"a\": 1}")]
        );

        Assert.True(outcome.BranchChanged);
        Assert.Empty(outcome.AppliedFiles);
        Assert.Equal("{}", Read("App/a.json"));
    }

    [Theory]
    [InlineData("../outside.json")]
    [InlineData(".git/config")]
    [InlineData("App/.GIT/hooks/pre-commit")]
    public async Task ApplyAsync_RefusesAPathThatTheFileApisRefuse(string path)
    {
        await Assert.ThrowsAsync<ArgumentException>(() =>
            Apply(Change("App/a.json", "{}", "{\"a\": 1}"), Change(path, null, "x"))
        );

        Assert.Equal("{}", Read("App/a.json"));
    }

    private Task<AssistantChangeSetOutcome> Apply(params AssistantFileChange[] changes) =>
        _workingCopy.ApplyAsync(_editingContext, CurrentBranch(), changes);

    private static AssistantFileChange Change(string path, string before, string after) =>
        new(
            path,
            before is null ? null : Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(before))),
            after is null ? null : Encoding.UTF8.GetBytes(after)
        );

    private string CurrentBranch()
    {
        using var repo = new Repository(_repoDir);
        return repo.Head.FriendlyName;
    }

    private void Write(string path, string content)
    {
        string fullPath = Path.Join(_repoDir, path);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        File.WriteAllText(fullPath, content);
    }

    private string Read(string path) => File.ReadAllText(Path.Join(_repoDir, path));

    public void Dispose()
    {
        if (Directory.Exists(_repoDir))
        {
            Directory.Delete(_repoDir, recursive: true);
        }

        GC.SuppressFinalize(this);
    }
}
