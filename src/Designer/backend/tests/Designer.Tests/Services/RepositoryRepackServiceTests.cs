using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Configuration;
using Altinn.Studio.Designer.Infrastructure.GitRepository;
using Altinn.Studio.Designer.Middleware.UserRequestSynchronization.Abstractions;
using Altinn.Studio.Designer.Middleware.UserRequestSynchronization.Services;
using Altinn.Studio.Designer.Models;
using Altinn.Studio.Designer.Services.Implementation;
using Altinn.Studio.Designer.Services.Models;
using LibGit2Sharp;
using Medallion.Threading;
using Medallion.Threading.FileSystem;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;
using Commit = LibGit2Sharp.Commit;
using Signature = LibGit2Sharp.Signature;

namespace Designer.Tests.Services;

public sealed class RepositoryRepackServiceTests : IDisposable
{
    private readonly string _rootDirectory = Directory.CreateTempSubdirectory().FullName;

    [Fact]
    public async Task RepackAsync_PacksAClonePastTheThreshold()
    {
        string repositoryPath = CreateRepositoryWithLooseObjects("many-objects", looseObjectsInSample: 2);
        string headCommit = ReadHeadCommit(repositoryPath);
        RepositoryRepackService service = CreateService(CreateSettings());

        RepositoryRepackResult result = await service.RepackAsync();

        Assert.Equal(new RepositoryRepackResult(1, 1, 0, 0, 0), result);
        Assert.Equal(0, CountLooseObjects(repositoryPath));
        Assert.Single(Directory.GetFiles(Path.Combine(repositoryPath, ".git", "objects", "pack"), "*.pack"));
        using var repository = new Repository(repositoryPath);
        Assert.Equal(headCommit, repository.Head.Tip.Sha);
        Assert.All(repository.Head.Tip.Tree, entry => Assert.NotNull(((Blob)entry.Target).GetContentText()));
    }

    [Fact]
    public async Task RepackAsync_LeavesAClonePastNeitherThreshold()
    {
        string repositoryPath = CreateRepositoryWithLooseObjects("few-objects", looseObjectsInSample: 1);
        int looseObjects = CountLooseObjects(repositoryPath);
        RepositoryRepackService service = CreateService(CreateSettings());

        RepositoryRepackResult result = await service.RepackAsync();

        Assert.Equal(new RepositoryRepackResult(1, 0, 0, 0, 0), result);
        Assert.Equal(looseObjects, CountLooseObjects(repositoryPath));
    }

    [Fact]
    public async Task RepackAsync_PacksAClonePastThePackLimit()
    {
        string repositoryPath = CreateRepositoryWithLooseObjects("many-packs", looseObjectsInSample: 1);
        SchedulingSettings settings = CreateSettings();
        for (int pack = 0; pack <= settings.RepositoryCleanup.RepackPackThreshold; pack++)
        {
            AddCommitInItsOwnPack(repositoryPath, pack);
        }
        RepositoryRepackService service = CreateService(settings);

        RepositoryRepackResult result = await service.RepackAsync();

        Assert.Equal(new RepositoryRepackResult(1, 1, 0, 0, 0), result);
        Assert.Single(Directory.GetFiles(Path.Combine(repositoryPath, ".git", "objects", "pack"), "*.pack"));
    }

    [Fact]
    public async Task RepackAsync_DoesNotCountPackFilesWithoutAnIndex()
    {
        string repositoryPath = CreateRepositoryWithLooseObjects("orphan-packs", looseObjectsInSample: 1);
        SchedulingSettings settings = CreateSettings();
        string packPath = Path.Combine(repositoryPath, ".git", "objects", "pack");
        Directory.CreateDirectory(packPath);
        for (int pack = 0; pack <= settings.RepositoryCleanup.RepackPackThreshold; pack++)
        {
            File.WriteAllText(Path.Combine(packPath, $"pack-{pack:x40}.pack"), "");
        }
        RepositoryRepackService service = CreateService(settings);

        RepositoryRepackResult result = await service.RepackAsync();

        Assert.Equal(new RepositoryRepackResult(1, 0, 0, 0, 0), result);
    }

    [Fact]
    public async Task RepackAsync_DeletesStaleTemporaryPackFiles()
    {
        string repositoryPath = CreateRepositoryWithLooseObjects("leftovers", looseObjectsInSample: 2);
        string packPath = Path.Combine(repositoryPath, ".git", "objects", "pack");
        Directory.CreateDirectory(packPath);
        string[] stale =
        [
            Path.Combine(packPath, ".tmp-123-pack-0123456789abcdef.pack"),
            Path.Combine(packPath, "tmp_pack_AbCdEf"),
            Path.Combine(packPath, "pack_git2_0123456789abcdef"),
        ];
        foreach (string path in stale)
        {
            File.WriteAllText(path, "partial");
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-2));
        }
        string fresh = Path.Combine(packPath, ".tmp-456-pack-fedcba9876543210.pack");
        File.WriteAllText(fresh, "being written");
        RepositoryRepackService service = CreateService(CreateSettings());

        RepositoryRepackResult result = await service.RepackAsync();

        Assert.Equal(new RepositoryRepackResult(1, 1, 0, 0, 0), result);
        Assert.All(stale, path => Assert.False(File.Exists(path)));
        Assert.True(File.Exists(fresh));
    }

    [Fact]
    public async Task RepackAsync_SkipsALockedClone()
    {
        string repositoryPath = CreateRepositoryWithLooseObjects("locked", looseObjectsInSample: 2);
        int looseObjects = CountLooseObjects(repositoryPath);
        var lockService = new Mock<ILockService>();
        lockService
            .Setup(service =>
                service.AcquireRepoUserWideLockAsync(
                    It.IsAny<AltinnRepoEditingContext>(),
                    It.IsAny<TimeSpan?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ThrowsAsync(new TimeoutException());
        RepositoryRepackService service = CreateService(CreateSettings(), lockService.Object);

        RepositoryRepackResult result = await service.RepackAsync();

        Assert.Equal(new RepositoryRepackResult(1, 0, 0, 1, 0), result);
        Assert.Equal(looseObjects, CountLooseObjects(repositoryPath));
    }

    [Fact]
    public async Task RepackAsync_StopsWhenTheLockIsLostAndGoesOn()
    {
        CreateRepositoryWithLooseObjects("lock-lost", looseObjectsInSample: 2);
        string nextRepository = CreateRepositoryWithLooseObjects("next", looseObjectsInSample: 2);
        // Releasing a lost lock fails, as the connection that held it is gone.
        var lostHandle = new Mock<IDistributedSynchronizationHandle>();
        lostHandle.SetupGet(instance => instance.HandleLostToken).Returns(new CancellationToken(canceled: true));
        lostHandle
            .Setup(instance => instance.DisposeAsync())
            .Returns(ValueTask.FromException(new InvalidOperationException("Connection is not open")));
        var heldHandle = new Mock<IDistributedSynchronizationHandle>();
        var lockService = new Mock<ILockService>();
        lockService
            .Setup(service =>
                service.AcquireRepoUserWideLockAsync(
                    It.IsAny<AltinnRepoEditingContext>(),
                    It.IsAny<TimeSpan?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(
                (AltinnRepoEditingContext context, TimeSpan? _, CancellationToken _) =>
                    context.Repo == "lock-lost" ? lostHandle.Object : heldHandle.Object
            );
        RepositoryRepackService service = CreateService(CreateSettings(), lockService.Object);

        RepositoryRepackResult result = await service.RepackAsync();

        Assert.Equal(new RepositoryRepackResult(2, 1, 1, 0, 0), result);
        Assert.Equal(0, CountLooseObjects(nextRepository));
    }

    [Fact]
    public async Task RepackAsync_SkipsLinkedClones()
    {
        string repositoryPath = CreateRepositoryWithLooseObjects("real", looseObjectsInSample: 2);
        Directory.CreateSymbolicLink(Path.Combine(_rootDirectory, "test-user", "ttd", "linked"), repositoryPath);
        string otherClone = Path.Combine(_rootDirectory, "test-user", "ttd", "linked-git");
        Directory.CreateDirectory(otherClone);
        Directory.CreateSymbolicLink(Path.Combine(otherClone, ".git"), Path.Combine(repositoryPath, ".git"));
        SchedulingSettings settings = CreateSettings();
        settings.RepositoryCleanup.MaxRepacksPerRun = 1;
        RepositoryRepackService service = CreateService(settings);

        RepositoryRepackResult result = await service.RepackAsync();

        Assert.Equal(new RepositoryRepackResult(1, 1, 0, 0, 0), result);
    }

    [Fact]
    public async Task RepackAsync_CountsClonesPastTheRunLimit()
    {
        CreateRepositoryWithLooseObjects("first", looseObjectsInSample: 2);
        CreateRepositoryWithLooseObjects("second", looseObjectsInSample: 2);
        SchedulingSettings settings = CreateSettings();
        settings.RepositoryCleanup.MaxRepacksPerRun = 1;
        RepositoryRepackService service = CreateService(settings);

        RepositoryRepackResult result = await service.RepackAsync();

        Assert.Equal(new RepositoryRepackResult(2, 1, 0, 0, 1), result);
    }

    [Fact]
    public async Task RepackAsync_CountsAFailedRepackAndGoesOn()
    {
        string brokenRepository = CreateRepositoryWithLooseObjects("broken", looseObjectsInSample: 2);
        File.AppendAllText(Path.Combine(brokenRepository, ".git", "config"), "\n[[not a section\n");
        string goodRepository = CreateRepositoryWithLooseObjects("good", looseObjectsInSample: 2);
        RepositoryRepackService service = CreateService(CreateSettings());

        RepositoryRepackResult result = await service.RepackAsync();

        Assert.Equal(new RepositoryRepackResult(2, 1, 1, 0, 0), result);
        Assert.Equal(0, CountLooseObjects(goodRepository));
    }

    public void Dispose()
    {
        // Git and libgit2 write objects and packs read-only, which Windows doesn't delete.
        foreach (string path in Directory.EnumerateFiles(_rootDirectory, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(path, FileAttributes.Normal);
        }

        Directory.Delete(_rootDirectory, recursive: true);
    }

    private static SchedulingSettings CreateSettings() =>
        new()
        {
            RepositoryCleanup = new RepositoryCleanupSettings
            {
                RepackLooseObjectThreshold = 256,
                RepackPackThreshold = 3,
                MaxRepacksPerRun = 10,
                RepackTimeoutMinutes = 1,
                LockTimeoutSeconds = 1,
            },
        };

    private RepositoryRepackService CreateService(SchedulingSettings settings, ILockService lockService = null)
    {
        if (lockService is null)
        {
            string lockDirectory = Path.Combine(_rootDirectory, ".locks");
            Directory.CreateDirectory(lockDirectory);
            lockService = new LockService(new FileDistributedSynchronizationProvider(new DirectoryInfo(lockDirectory)));
        }

        var candidateSource = new RepositoryCleanupCandidateSource(
            new ServiceRepositorySettings { RepositoryLocation = _rootDirectory },
            new CustomTemplateSettings(),
            new RepositoryFileTimestampScanner(NullLogger<RepositoryFileTimestampScanner>.Instance),
            NullLogger<RepositoryCleanupCandidateSource>.Instance
        );
        return new RepositoryRepackService(
            settings,
            candidateSource,
            lockService,
            new GitCommandLine(),
            TimeProvider.System,
            NullLogger<RepositoryRepackService>.Instance
        );
    }

    /// <summary>
    /// Commits blobs until the object folder git samples, <c>17</c>, holds the given number of loose objects. Git
    /// estimates 256 loose objects for each.
    /// </summary>
    private string CreateRepositoryWithLooseObjects(string name, int looseObjectsInSample)
    {
        string repositoryPath = Path.Combine(_rootDirectory, "test-user", "ttd", name);
        Repository.Init(repositoryPath);
        using var repository = new Repository(repositoryPath);
        var tree = new TreeDefinition();
        string samplePath = Path.Combine(repositoryPath, ".git", "objects", "17");
        for (int index = 0; SampledLooseObjects(samplePath) < looseObjectsInSample; index++)
        {
            using var content = new MemoryStream(System.Text.Encoding.UTF8.GetBytes($"{name} {index}"));
            Blob blob = repository.ObjectDatabase.CreateBlob(content);
            tree.Add($"file-{index}.txt", blob, Mode.NonExecutableFile);
        }

        CommitTree(repository, tree, "Add files");
        // The tree and commit can land in the sample folder too.
        if (SampledLooseObjects(samplePath) < looseObjectsInSample)
        {
            throw new InvalidOperationException("The sample folder lost objects.");
        }

        return repositoryPath;
    }

    private static void AddCommitInItsOwnPack(string repositoryPath, int index)
    {
        using (var repository = new Repository(repositoryPath))
        {
            var tree = TreeDefinition.From(repository.Head.Tip);
            using var content = new MemoryStream(System.Text.Encoding.UTF8.GetBytes($"pack {index}"));
            tree.Add($"pack-{index}.txt", repository.ObjectDatabase.CreateBlob(content), Mode.NonExecutableFile);
            CommitTree(repository, tree, $"Pack {index}");
            repository.ObjectDatabase.Pack(
                new PackBuilderOptions(Path.Combine(repositoryPath, ".git", "objects", "pack")),
                builder => builder.AddRecursively(repository.Head.Tip)
            );
        }
    }

    private static void CommitTree(Repository repository, TreeDefinition tree, string message)
    {
        var signature = new Signature("test-user", "test-user@example.com", DateTimeOffset.UnixEpoch);
        Commit[] parents = repository.Head.Tip is null ? [] : [repository.Head.Tip];
        Commit commit = repository.ObjectDatabase.CreateCommit(
            signature,
            signature,
            message,
            repository.ObjectDatabase.CreateTree(tree),
            parents,
            prettifyMessage: true
        );
        repository.Refs.Add(repository.Head.CanonicalName, commit.Id, allowOverwrite: true);
    }

    private static string ReadHeadCommit(string repositoryPath)
    {
        using var repository = new Repository(repositoryPath);
        return repository.Head.Tip.Sha;
    }

    private static int SampledLooseObjects(string samplePath) =>
        Directory.Exists(samplePath) ? Directory.GetFiles(samplePath).Length : 0;

    private static int CountLooseObjects(string repositoryPath) =>
        Directory
            .GetDirectories(Path.Combine(repositoryPath, ".git", "objects"))
            .Where(directory => Path.GetFileName(directory).Length == 2)
            .Sum(directory => Directory.GetFiles(directory).Length);
}
