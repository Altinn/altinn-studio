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
    public async Task Apply_WritesNewChangedAndDeletedFilesAndMarksTheWorkingCopy()
    {
        AssistantChangeSetOutcome outcome = await Apply(
            Change("App/a.json", "{}", "{\"a\": 1}"),
            Change("App/ui/new.json", null, "{}"),
            Change("App/old.json", "[]", null)
        );

        Assert.IsType<AssistantChangeSetOutcome.Applied>(outcome);
        Assert.Equal("{\"a\": 1}", Read("App/a.json"));
        Assert.Equal("{}", Read("App/ui/new.json"));
        Assert.False(File.Exists(Path.Join(_repoDir, "App/old.json")));
        Assert.True(AssistantAttribution.IsMarked(GitDirectory));
    }

    [Fact]
    public async Task Apply_WritesNothingWhenTheDeveloperChangedAFileWhileTheAssistantWorked()
    {
        Write("App/old.json", "[1]");

        AssistantChangeSetOutcome outcome = await Apply(
            Change("App/a.json", "{}", "{\"a\": 1}"),
            Change("App/old.json", "[]", "[2]")
        );

        Assert.Equal(["App/old.json"], Assert.IsType<AssistantChangeSetOutcome.Conflict>(outcome).Files);
        Assert.Equal("{}", Read("App/a.json"));
        Assert.False(AssistantAttribution.IsMarked(GitDirectory));
    }

    [Fact]
    public async Task Apply_AcceptsAChangeSetThatAnotherReplicaAppliedAlready()
    {
        AssistantFileChange[] changes = [Change("App/a.json", "{}", "{\"a\": 1}"), Change("App/old.json", "[]", null)];
        await Apply(changes);
        // The developer committed the changes before the second apply.
        AssistantAttribution.Clear(GitDirectory);

        AssistantChangeSetOutcome outcome = await Apply(changes);

        Assert.IsType<AssistantChangeSetOutcome.Applied>(outcome);
        Assert.False(AssistantAttribution.IsMarked(GitDirectory));
    }

    [Fact]
    public async Task Apply_PutsBackTheFilesWhenAWriteFails()
    {
        // A file cannot replace a folder.
        Write("App/folder/file.json", "{}");

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Apply(
                Change("App/a.json", "{}", "{\"a\": 1}"),
                Change("App/old.json", "[]", null),
                Change("App/folder", null, "{}")
            )
        );

        Assert.Equal("{}", Read("App/a.json"));
        Assert.Equal("[]", Read("App/old.json"));
        Assert.False(AssistantAttribution.IsMarked(GitDirectory));
    }

    [Fact]
    public async Task Apply_WritesNothingWhenTheWorkingCopyIsOnAnotherBranch()
    {
        AssistantChangeSetOutcome outcome = await _workingCopy.Apply(
            _editingContext,
            "another-branch",
            [Change("App/a.json", "{}", "{\"a\": 1}")]
        );

        Assert.IsType<AssistantChangeSetOutcome.BranchChanged>(outcome);
        Assert.Equal("{}", Read("App/a.json"));
    }

    [Theory]
    [InlineData("../outside.json")]
    [InlineData(".git/config")]
    [InlineData("App/.GIT/hooks/pre-commit")]
    public async Task Apply_RefusesAPathThatTheFileApisRefuse(string path)
    {
        await Assert.ThrowsAsync<ArgumentException>(() =>
            Apply(Change("App/a.json", "{}", "{\"a\": 1}"), Change(path, null, "x"))
        );

        Assert.Equal("{}", Read("App/a.json"));
    }

    [Theory]
    [InlineData("App/linked.json", false)]
    [InlineData("App/linked/target.json", true)]
    public async Task Apply_RefusesAPathThroughALink(string path, bool linkTheDirectory)
    {
        using var target = new LinkTargetDirectory("target.json", "outside");
        if (linkTheDirectory)
        {
            target.LinkDirectoryFrom(Path.Join(_repoDir, "App", "linked"));
        }
        else
        {
            target.LinkFileFrom(Path.Join(_repoDir, "App", "linked.json"));
        }

        await Assert.ThrowsAsync<ArgumentException>(() =>
            Apply(Change("App/a.json", "{}", "{\"a\": 1}"), Change(path, "outside", "x"))
        );

        Assert.Equal("{}", Read("App/a.json"));
        Assert.Equal("outside", File.ReadAllText(target.FilePath));
    }

    private Task<AssistantChangeSetOutcome> Apply(params AssistantFileChange[] changes) =>
        _workingCopy.Apply(_editingContext, CurrentBranch(), changes);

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

    private string GitDirectory => Path.Join(_repoDir, ".git");

    public void Dispose()
    {
        if (Directory.Exists(_repoDir))
        {
            // Git writes objects read-only, which Windows doesn't delete.
            foreach (string path in Directory.EnumerateFiles(_repoDir, "*", SearchOption.AllDirectories))
            {
                File.SetAttributes(path, FileAttributes.Normal);
            }

            Directory.Delete(_repoDir, recursive: true);
        }

        GC.SuppressFinalize(this);
    }
}
