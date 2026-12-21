using System;
using System.Collections.Generic;
using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;
using Altinn.Studio.Designer.Clients.Interfaces;
using Altinn.Studio.Designer.Filters.Deployments;
using Altinn.Studio.Designer.Services.Implementation;
using Altinn.Studio.Designer.Services.Models;
using Moq;
using Xunit;

namespace Designer.Tests.Services;

public class ReleaseAcceptorTests
{
    private const string Org = "ttd";
    private const string App = "app";
    private const string Commit = "0123456789abcdef0123456789abcdef01234567";
    private const string DeploymentHeader = "apiVersion: altinn.studio/v1\nkind: App\n";
    private readonly List<TarEntry> _entries = [];

    private static readonly AppContract Contract = Altinn.Studio.Common.AppContractResources.Read(
        typeof(ReleaseAcceptor).Assembly
    );

    private readonly Mock<IGiteaClient> _gitea = new();
    private readonly Dictionary<string, string> _files = new(StringComparer.Ordinal);
    private string _archivedCommit = Commit;

    public ReleaseAcceptorTests()
    {
        _gitea
            .Setup(g => g.GetLatestCommitOnBranch(Org, App, Commit, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Commit);
        _gitea
            .Setup(g => g.GetArchiveAsync(Org, App, Commit, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => Archive());
    }

    [Theory]
    [InlineData("8.11.0")]
    [InlineData("9.0.0-preview.17")]
    public async Task Accept_GivesAnAppFromBeforeTheContractAReleaseWithoutRuntimeVersion(string libraryVersion)
    {
        _files["App/App.csproj"] = Project(libraryVersion);
        _files["Dockerfile"] = "FROM scratch";

        var version = Assert.IsType<AcceptedRelease.WithoutRuntimeVersion>(await Accept());

        Assert.Equal(libraryVersion, version.LibraryVersion?.Value);
    }

    [Theory]
    [InlineData("9.0.0")]
    [InlineData("9.0.0-rc.1")]
    public async Task Accept_GivesAV9AppRuntimeVersion9(string libraryVersion)
    {
        _files["App/App.csproj"] = Project(libraryVersion);

        var version = Assert.IsType<AcceptedRelease.OnRuntimeVersion>(await Accept());

        Assert.Equal(9, version.RuntimeVersion.Number);
        Assert.Equal(libraryVersion, version.LibraryVersion?.Value);
        Assert.Equal("""{"apiVersion":"altinn.studio/v1","kind":"App","spec":{}}""", version.Spec.Record());
    }

    [Fact]
    public async Task Accept_RecordsTheSpecOfAV9App()
    {
        _files["App/App.csproj"] = Project("9.0.0");
        _files["deployment/app.yaml"] =
            DeploymentHeader + "spec:\n  scaling:\n    horizontal:\n      fixed:\n        replicas: 2\n";

        var version = Assert.IsType<AcceptedRelease.OnRuntimeVersion>(await Accept());

        Assert.Equal(
            """{"apiVersion":"altinn.studio/v1","kind":"App","spec":{"scaling":{"horizontal":{"fixed":{"replicas":2}}}}}""",
            version.Spec.Record()
        );
    }

    [Fact]
    public async Task Accept_GivesAnAppOfAnotherKindTheRuntimeVersionItSets()
    {
        _files["Dockerfile"] = "FROM scratch";
        _files["deployment/app.yaml"] = DeploymentHeader + "spec:\n  runtimeVersion: 9\n";

        var version = Assert.IsType<AcceptedRelease.OnRuntimeVersion>(await Accept());

        Assert.Equal(9, version.RuntimeVersion.Number);
        Assert.Null(version.LibraryVersion?.Value);
        Assert.Equal(
            """{"apiVersion":"altinn.studio/v1","kind":"App","spec":{"runtimeVersion":9}}""",
            version.Spec.Record()
        );
    }

    [Fact]
    public async Task Accept_ReadsTheReleaseFromOneArchive()
    {
        _files["App/App.csproj"] = Project("9.0.0");
        _files["App/models/model.cs"] = "class Model {}";

        await Accept();

        _gitea.Verify(g => g.GetLatestCommitOnBranch(Org, App, Commit, It.IsAny<CancellationToken>()), Times.Once);
        _gitea.Verify(g => g.GetArchiveAsync(Org, App, Commit, It.IsAny<CancellationToken>()), Times.Once);
        _gitea.VerifyNoOtherCalls();
    }

    // The build gets the same commit, so a branch that moves in between cannot give it another.
    [Fact]
    public async Task Accept_AcceptsTheCommitABranchNamesNow()
    {
        _files["App/App.csproj"] = Project("9.0.0");
        _gitea
            .Setup(g => g.GetLatestCommitOnBranch(Org, App, "master", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Commit);

        AcceptedCommit accepted = await new ReleaseAcceptor(_gitea.Object, Contract).Accept(
            Org,
            App,
            "master",
            CancellationToken.None
        );

        Assert.Equal(Commit, accepted.Commit);
        _gitea.Verify(g => g.GetArchiveAsync(Org, App, Commit, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("main")]
    public async Task Accept_FailsWhenGiteaNamesNoCommit(string commit)
    {
        _gitea
            .Setup(g => g.GetLatestCommitOnBranch(Org, App, Commit, It.IsAny<CancellationToken>()))
            .ReturnsAsync(commit);

        await Assert.ThrowsAsync<ReleaseArchiveException>(Accept);
    }

    [Theory]
    [InlineData("an empty body")]
    [InlineData("an empty archive")]
    [InlineData("a tar cut short")]
    [InlineData("only the header")]
    [InlineData("a sparse file")]
    public async Task Accept_FailsForAnArchiveThatIsNotWhole(string damage)
    {
        _files["App/App.csproj"] = Project("9.0.0");
        byte[] damaged = damage switch
        {
            "an empty body" => [],
            "an empty archive" => Gzip(new byte[1024]).ToArray(),
            "a tar cut short" => Gzip(Tar()[..1536]).ToArray(),
            "only the header" => Gzip(HeaderOnly()).ToArray(),
            "a sparse file" => Gzip(WithSparseFile()).ToArray(),
            _ => throw new ArgumentException(damage),
        };
        _gitea
            .Setup(g => g.GetArchiveAsync(Org, App, Commit, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new MemoryStream(damaged));

        await Assert.ThrowsAsync<ReleaseArchiveException>(Accept);
    }

    // Gitea makes SHA-256 repositories when asked to.
    [Fact]
    public async Task Accept_AcceptsACommitOfASha256Repository()
    {
        const string Sha256 = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
        _files["App/App.csproj"] = Project("9.0.0");
        _archivedCommit = Sha256;
        _gitea
            .Setup(g => g.GetLatestCommitOnBranch(Org, App, "main", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Sha256);
        _gitea
            .Setup(g => g.GetArchiveAsync(Org, App, Sha256, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => Archive());

        AcceptedCommit accepted = await new ReleaseAcceptor(_gitea.Object, Contract).Accept(
            Org,
            App,
            "main",
            CancellationToken.None
        );

        Assert.Equal(Sha256, accepted.Commit);
    }

    [Fact]
    public async Task Accept_FailsForAnEntryOutsideTheRepositorysFolder()
    {
        _files["App/App.csproj"] = Project("9.0.0");
        _entries.Add(File("other/notes.txt", "notes"));

        await Assert.ThrowsAsync<ReleaseArchiveException>(Accept);
    }

    [Theory]
    [InlineData("fedcba9876543210fedcba9876543210fedcba98")]
    [InlineData(null)]
    public async Task Accept_FailsForAnArchiveOfAnotherCommit(string archivedCommit)
    {
        _files["App/App.csproj"] = Project("9.0.0");
        _archivedCommit = archivedCommit;

        await Assert.ThrowsAsync<ReleaseArchiveException>(Accept);
    }

    [Theory]
    [InlineData("app/App/App.csproj")]
    [InlineData("app/.gitattributes")]
    public async Task Accept_FailsForAFileItReadsTwice(string name)
    {
        _files["App/App.csproj"] = Project("9.0.0");
        _files[".gitattributes"] = "* text=auto";
        _entries.Add(File(name, Project("8.0.0")));

        await Assert.ThrowsAsync<ReleaseArchiveException>(Accept);
    }

    [Fact]
    public async Task Accept_FailsWhenGiteaStopsSendingTheArchive()
    {
        _gitea
            .Setup(g => g.GetArchiveAsync(Org, App, Commit, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new StalledStream());

        await Assert.ThrowsAsync<ReleaseArchiveException>(() =>
            new ReleaseAcceptor(_gitea.Object, Contract, TimeSpan.FromMilliseconds(200), 1L << 30).Accept(
                Org,
                App,
                Commit,
                CancellationToken.None
            )
        );
    }

    // The headers count too: these hold more than the limit, though the entries have no data.
    [Fact]
    public async Task Accept_CountsWhatItReadsAgainstTheLimit()
    {
        _files["App/App.csproj"] = Project("9.0.0");
        _entries.Add(
            new PaxTarEntry(
                TarEntryType.RegularFile,
                "app/notes.txt",
                new Dictionary<string, string> { ["comment"] = new string('x', 100_000) }
            )
        );

        var ex = await Assert.ThrowsAsync<ReleaseRefusedException>(() =>
            new ReleaseAcceptor(_gitea.Object, Contract, TimeSpan.FromMinutes(1), 64 << 10).Accept(
                Org,
                App,
                Commit,
                CancellationToken.None
            )
        );

        Assert.Equal("RepositoryTooLarge", Assert.Single(ex.Problems).Kind);
    }

    // The tar reader holds a header in memory, so reading stops in a header past the limit, not after it. The header
    // is just under the 1 MiB that the tar reader reads at most of one.
    [Fact]
    public async Task Accept_StopsReadingInsideAHeaderPastTheLimit()
    {
        _files["App/App.csproj"] = Project("9.0.0");
        _entries.Add(
            new PaxTarEntry(
                TarEntryType.RegularFile,
                "app/notes.txt",
                new Dictionary<string, string> { ["comment"] = new string('x', 1_000_000) }
            )
        );
        var archive = new CountingStream(Gzip(Tar(), CompressionLevel.NoCompression));
        _gitea.Setup(g => g.GetArchiveAsync(Org, App, Commit, It.IsAny<CancellationToken>())).ReturnsAsync(archive);

        var ex = await Assert.ThrowsAsync<ReleaseRefusedException>(() =>
            new ReleaseAcceptor(_gitea.Object, Contract, TimeSpan.FromMinutes(1), 64 << 10).Accept(
                Org,
                App,
                Commit,
                CancellationToken.None
            )
        );

        Assert.Equal("RepositoryTooLarge", Assert.Single(ex.Problems).Kind);
        Assert.True(archive.BytesRead < 512 << 10, $"It read {archive.BytesRead} bytes.");
    }

    // From .NET 11 the tar reader refuses a header of more than 1 MiB before it reads one, however much may be read.
    [Fact]
    public async Task Accept_FailsForAHeaderLargerThanTheTarReaderReads()
    {
        _files["App/App.csproj"] = Project("9.0.0");
        _entries.Add(
            new PaxTarEntry(
                TarEntryType.RegularFile,
                "app/notes.txt",
                new Dictionary<string, string> { ["comment"] = new string('x', 4 << 20) }
            )
        );
        var archive = new CountingStream(Gzip(Tar(), CompressionLevel.NoCompression));
        _gitea.Setup(g => g.GetArchiveAsync(Org, App, Commit, It.IsAny<CancellationToken>())).ReturnsAsync(archive);

        await Assert.ThrowsAsync<ReleaseArchiveException>(Accept);

        Assert.True(archive.BytesRead < 1 << 20, $"It read {archive.BytesRead} bytes.");
    }

    [Fact]
    public async Task Accept_CountsTheGitAttributesFilesItReads()
    {
        _files["App/App.csproj"] = Project("9.0.0");
        for (int i = 0; i < 198; i++)
        {
            _files[$"lib/Lib{i}/Lib{i}.csproj"] = "<Project />";
        }

        _files[".gitattributes"] = "* text=auto";
        Assert.IsType<AcceptedRelease.OnRuntimeVersion>(await Accept());

        _files["App/.gitattributes"] = "* text=auto";
        var ex = await Assert.ThrowsAsync<ReleaseRefusedException>(Accept);
        Assert.Equal("TooManyFiles", Assert.Single(ex.Problems).Kind);
    }

    [Fact]
    public async Task Accept_StopsForAnInvalidDeploymentFile()
    {
        _files["App/App.csproj"] = Project("9.0.0");
        _files["deployment/app.yaml"] = DeploymentHeader + "spec:\n  replicaCount: 2\n";

        var ex = await Assert.ThrowsAsync<ReleaseRefusedException>(Accept);

        Assert.Equal(ReleaseErrorCodes.AppSpecInvalid, ex.Code);
        ReleaseProblem problem = Assert.Single(ex.Problems);
        Assert.Equal("UnknownField", problem.Kind);
        Assert.Equal("/spec/replicaCount", problem.Path);
        Assert.Equal(new TextRange(new TextPosition(4, 3), new TextPosition(4, 15)), problem.Range);
        Assert.Equal("replicaCount", problem.Values["name"]);
    }

    // Each app of the repository's owner answers under its own path under /<org>/, so a route there takes another's.
    // The release is for the owner, and the file reads the same for every owner, so the release refuses it.
    [Fact]
    public async Task Accept_StopsForARouteUnderThePathOfTheOwnersApps()
    {
        _files["App/App.csproj"] = Project("9.0.0");
        _files["deployment/app.yaml"] =
            DeploymentHeader
            + "spec:\n  routes:\n    paths: [/api/, /ttd/other-app/]\n"
            + "  environments:\n    tt02:\n      routes:\n        paths: [/ttd/]\n";

        var ex = await Assert.ThrowsAsync<ReleaseRefusedException>(Accept);

        Assert.Equal(ReleaseErrorCodes.AppSpecInvalid, ex.Code);
        Assert.Collection(
            ex.Problems,
            problem =>
            {
                Assert.Equal("RoutePathOfApps", problem.Kind);
                Assert.Equal("/spec/routes/paths/1", problem.Path);
                Assert.Equal("/ttd/other-app/", problem.Values["value"]);
                Assert.Equal("/ttd/", problem.Values["appsPath"]);
            },
            problem =>
            {
                Assert.Equal("RoutePathOfApps", problem.Kind);
                Assert.Equal("/spec/environments/tt02/routes/paths/0", problem.Path);
                Assert.Equal("/ttd/", problem.Values["value"]);
            }
        );
    }

    // The frontend picks the text for a file that is not YAML by the name of the reason.
    [Fact]
    public async Task Accept_SaysWhyADeploymentFileIsNotYaml()
    {
        _files["App/App.csproj"] = Project("9.0.0");
        _files["deployment/app.yaml"] = DeploymentHeader + "spec:\n\tsecrets:\n\t\tall: true\n";

        var ex = await Assert.ThrowsAsync<ReleaseRefusedException>(Accept);

        Assert.Equal(ReleaseErrorCodes.AppSpecInvalid, ex.Code);
        ReleaseProblem problem = Assert.Single(ex.Problems);
        Assert.Equal("NotYaml", problem.Kind);
        Assert.Equal("TabIndentation", problem.Values["reason"]);
    }

    // The YAML library Designer uses builds its tree by recursion, so a file this deep would end the process.
    [Fact]
    public async Task Accept_StopsForADeploymentFileNestedTooDeep()
    {
        _files["App/App.csproj"] = Project("9.0.0");
        _files["deployment/app.yaml"] = "spec: " + new string('[', 200_000);

        var ex = await Assert.ThrowsAsync<ReleaseRefusedException>(Accept);

        Assert.Equal(ReleaseErrorCodes.AppSpecInvalid, ex.Code);
        ReleaseProblem problem = Assert.Single(ex.Problems);
        Assert.Equal("TooDeep", problem.Kind);
        Assert.Equal(32, problem.Values["maxDepth"]);
    }

    [Fact]
    public async Task Accept_StopsWhenAFormAppSetsARuntimeVersion()
    {
        _files["App/App.csproj"] = Project("9.0.0");
        _files["deployment/app.yaml"] = DeploymentHeader + "spec:\n  runtimeVersion: 9\n";

        var ex = await Assert.ThrowsAsync<ReleaseRefusedException>(Accept);

        Assert.Equal(ReleaseErrorCodes.RuntimeVersionUnclear, ex.Code);
        ReleaseProblem problem = Assert.Single(ex.Problems);
        Assert.Equal("SetByFormsApp", problem.Kind);
        Assert.Equal(9, problem.Values["runtimeVersion"]);
    }

    [Fact]
    public async Task Accept_RefusesADeploymentFileTooLargeToRead()
    {
        _files["App/App.csproj"] = Project("9.0.0");
        _files["deployment/app.yaml"] = DeploymentHeader + new string('#', 5 << 20);

        var ex = await Assert.ThrowsAsync<ReleaseRefusedException>(Accept);

        Assert.Equal(ReleaseErrorCodes.AppSpecInvalid, ex.Code);
        ReleaseProblem problem = Assert.Single(ex.Problems);
        Assert.Equal("FileTooLarge", problem.Kind);
        Assert.Equal("deployment/app.yaml", problem.Values["file"]);
        Assert.Equal(4L, problem.Values["maxMebibytes"]);
    }

    [Fact]
    public async Task Accept_SkipsLargeFilesTheAppModelDoesNotNeed()
    {
        _files["App/App.csproj"] = Project("9.0.0");
        _files["App/wwwroot/video.mp4"] = new string('x', 5 << 20);

        var version = Assert.IsType<AcceptedRelease.OnRuntimeVersion>(await Accept());

        Assert.Equal(9, version.RuntimeVersion.Number);
    }

    [Fact]
    public async Task Accept_ReadsAPathWithCharactersAUrlWouldEndAt()
    {
        _files["App/App#1.csproj"] = Project("9.0.0");
        _files["Dockerfile"] = "FROM scratch";

        var version = Assert.IsType<AcceptedRelease.OnRuntimeVersion>(await Accept());

        Assert.Equal(9, version.RuntimeVersion.Number);
    }

    [Fact]
    public async Task Accept_GivesAV9AppWithoutADockerfileStudiosDefault()
    {
        _files["App/App.csproj"] = Project("9.0.0");

        var release = Assert.IsType<AcceptedRelease.OnRuntimeVersion>(await Accept());

        Assert.Equal("9-11.0", Assert.IsType<ReleaseDockerfile.FormsAppDefault>(release.Dockerfile).Line.Name);
    }

    [Theory]
    [InlineData("9.0.0", "", "NoBaseImageLine")]
    [InlineData(
        "9.0.0",
        "<TargetFramework>net11.0</TargetFramework><AssemblyName>Altinn.App</AssemblyName>",
        "OtherAssemblyName"
    )]
    [InlineData("8.11.0", "<TargetFramework>net8.0</TargetFramework>", "NotOnRuntimeVersion")]
    public async Task Accept_RefusesAnAppWithoutADockerfileThatTheDefaultDoesNotFit(
        string libraryVersion,
        string properties,
        string kind
    )
    {
        _files["App/App.csproj"] = Project(libraryVersion, properties);

        var ex = await Assert.ThrowsAsync<ReleaseRefusedException>(Accept);

        Assert.Equal(ReleaseErrorCodes.DockerfileMissing, ex.Code);
        Assert.Equal(kind, Assert.Single(ex.Problems).Kind);
    }

    [Theory]
    [InlineData(".gitattributes", "App/App.csproj export-ignore", "export-ignore")]
    [InlineData("App/.gitattributes", "App.csproj text\n*.yaml export-subst", "export-subst")]
    public async Task Accept_RefusesAGitAttributesFileThatChangesTheArchive(
        string file,
        string content,
        string attribute
    )
    {
        _files["App/App.csproj"] = Project("9.0.0");
        _files[file] = content;

        var ex = await Assert.ThrowsAsync<ReleaseRefusedException>(Accept);

        Assert.Equal(ReleaseErrorCodes.RuntimeVersionUnclear, ex.Code);
        ReleaseProblem problem = Assert.Single(ex.Problems);
        Assert.Equal("ExportAttribute", problem.Kind);
        Assert.Equal(file, problem.Values["file"]);
        Assert.Equal(attribute, problem.Values["attribute"]);
    }

    // The rule finds an attribute in any form, so a line that only unsets it refuses the release too, as intended.
    [Fact]
    public async Task Accept_RefusesAGitAttributesFileThatOnlyUnsetsTheAttributes()
    {
        _files["App/App.csproj"] = Project("9.0.0");
        _files[".gitattributes"] = "* text=auto\nApp/App.csproj -export-ignore !export-subst\n";

        var ex = await Assert.ThrowsAsync<ReleaseRefusedException>(Accept);

        Assert.Equal(["export-ignore", "export-subst"], ex.Problems.Select(p => p.Values["attribute"]));
    }

    [Fact]
    public async Task Accept_RefusesAnArchiveWithTooManyEntries()
    {
        _files["App/App.csproj"] = Project("9.0.0");
        for (int i = 0; i < 50_000; i++)
        {
            _entries.Add(new PaxTarEntry(TarEntryType.RegularFile, $"app/files/{i}.txt"));
        }

        var ex = await Assert.ThrowsAsync<ReleaseRefusedException>(Accept);

        ReleaseProblem problem = Assert.Single(ex.Problems);
        Assert.Equal("TooManyFilesInRepository", problem.Kind);
        Assert.Equal(50_000, problem.Values["max"]);
    }

    [Fact]
    public async Task Accept_RefusesAnArchiveThatHoldsTooManyBytes()
    {
        _gitea
            .Setup(g => g.GetArchiveAsync(Org, App, Commit, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => Gzip(EntryThatClaims(2L << 30)));

        var ex = await Assert.ThrowsAsync<ReleaseRefusedException>(Accept);

        ReleaseProblem problem = Assert.Single(ex.Problems);
        Assert.Equal("RepositoryTooLarge", problem.Kind);
        Assert.Equal(1024L, problem.Values["maxMebibytes"]);
    }

    // The build checks out the link and reads the file it points to, which the archive does not say.
    [Fact]
    public async Task Accept_RefusesADeploymentFileThatIsALink()
    {
        _files["App/App.csproj"] = Project("9.0.0");
        _entries.Add(Link("app/deployment/app.yaml", "../settings/app.yaml"));

        var ex = await Assert.ThrowsAsync<ReleaseRefusedException>(Accept);

        Assert.Equal(ReleaseErrorCodes.AppSpecInvalid, ex.Code);
        ReleaseProblem problem = Assert.Single(ex.Problems);
        Assert.Equal("NotAFile", problem.Kind);
        Assert.Equal("deployment/app.yaml", problem.Values["file"]);
    }

    [Fact]
    public async Task Accept_RefusesAProjectFileThatIsALink()
    {
        _entries.Add(Link("app/App/App.csproj", "../other.csproj"));

        var ex = await Assert.ThrowsAsync<ReleaseRefusedException>(Accept);

        Assert.Equal(ReleaseErrorCodes.RuntimeVersionUnclear, ex.Code);
        ReleaseProblem problem = Assert.Single(ex.Problems);
        Assert.Equal("NotAFile", problem.Kind);
        Assert.Equal("App/App.csproj", problem.Values["file"]);
    }

    [Fact]
    public async Task Accept_SkipsLinksTheAppModelDoesNotNeed()
    {
        _files["App/App.csproj"] = Project("9.0.0");
        _entries.Add(Link("app/App/wwwroot/logo.svg", "../../shared/logo.svg"));

        var version = Assert.IsType<AcceptedRelease.OnRuntimeVersion>(await Accept());

        Assert.Equal(9, version.RuntimeVersion.Number);
    }

    [Fact]
    public async Task Accept_DoesNotReadAPathThatLeavesTheApp()
    {
        _entries.Add(File("app/../App/App.csproj", Project("9.0.0")));
        _files["Dockerfile"] = "FROM scratch";

        Assert.IsType<AcceptedRelease.WithoutRuntimeVersion>(await Accept());
    }

    private async Task<AcceptedRelease> Accept() =>
        (await new ReleaseAcceptor(_gitea.Object, Contract).Accept(Org, App, Commit, CancellationToken.None)).Release;

    // The archive Gitea makes, with the repository in a folder of its name.
    private MemoryStream Archive() => Gzip(Tar());

    // What git archive writes: a header with the commit, then the repository in a folder of its name.
    private byte[] Tar()
    {
        using var tar = new MemoryStream();
        using (var writer = new TarWriter(tar, TarEntryFormat.Pax, leaveOpen: true))
        {
            if (_archivedCommit is not null)
            {
                writer.WriteEntry(
                    new PaxGlobalExtendedAttributesTarEntry(
                        new Dictionary<string, string> { ["comment"] = _archivedCommit }
                    )
                );
            }

            writer.WriteEntry(new PaxTarEntry(TarEntryType.Directory, "app/"));
            foreach ((string path, string content) in _files)
            {
                writer.WriteEntry(File($"app/{path}", content));
            }

            foreach (TarEntry entry in _entries)
            {
                writer.WriteEntry(entry);
            }
        }

        return tar.ToArray();
    }

    // git archive's header with the commit, and nothing after it.
    private static byte[] HeaderOnly()
    {
        using var tar = new MemoryStream();
        using (var writer = new TarWriter(tar, TarEntryFormat.Pax, leaveOpen: true))
        {
            writer.WriteEntry(
                new PaxGlobalExtendedAttributesTarEntry(new Dictionary<string, string> { ["comment"] = Commit })
            );
        }

        return tar.ToArray();
    }

    // The header and the repository's folder, then a GNU sparse file, which the tar reader does not read.
    private static byte[] WithSparseFile()
    {
        using var tar = new MemoryStream();
        var writer = new TarWriter(tar, TarEntryFormat.Pax, leaveOpen: true);
        writer.WriteEntry(
            new PaxGlobalExtendedAttributesTarEntry(new Dictionary<string, string> { ["comment"] = Commit })
        );
        writer.WriteEntry(new PaxTarEntry(TarEntryType.Directory, "app/"));
        byte[] start = tar.ToArray();

        using var sparse = new MemoryStream();
        using (var gnu = new TarWriter(sparse, TarEntryFormat.Gnu, leaveOpen: true))
        {
            gnu.WriteEntry(new GnuTarEntry(TarEntryType.RegularFile, "app/sparse.bin"));
        }

        byte[] header = sparse.ToArray()[..512];
        header[156] = (byte)'S';
        "        "u8.CopyTo(header.AsSpan(148));
        int checksum = 0;
        foreach (byte b in header)
        {
            checksum += b;
        }

        Encoding.ASCII.GetBytes(Convert.ToString(checksum, 8).PadLeft(6, '0') + "\0 ").CopyTo(header, 148);
        return [.. start, .. header, .. new byte[1024]];
    }

    private static PaxTarEntry File(string name, string content) =>
        new(TarEntryType.RegularFile, name) { DataStream = new MemoryStream(Encoding.UTF8.GetBytes(content)) };

    private static PaxTarEntry Link(string name, string target) =>
        new(TarEntryType.SymbolicLink, name) { LinkName = target };

    private static MemoryStream Gzip(byte[] tar, CompressionLevel level = CompressionLevel.Fastest)
    {
        var archive = new MemoryStream();
        using (var gzip = new GZipStream(archive, level, leaveOpen: true))
        {
            gzip.Write(tar);
        }

        archive.Position = 0;
        return archive;
    }

    // A tar of one entry whose header claims a size, without the data, as a hostile archive could have it.
    private static byte[] EntryThatClaims(long size)
    {
        using var tar = new MemoryStream();
        using (var writer = new TarWriter(tar, TarEntryFormat.Ustar, leaveOpen: true))
        {
            writer.WriteEntry(new UstarTarEntry(TarEntryType.RegularFile, "app/big.bin"));
        }

        byte[] header = tar.ToArray()[..512];
        Encoding.ASCII.GetBytes(Convert.ToString(size, 8).PadLeft(11, '0') + "\0").CopyTo(header, 124);
        "        "u8.CopyTo(header.AsSpan(148));
        int checksum = 0;
        foreach (byte b in header)
        {
            checksum += b;
        }

        Encoding.ASCII.GetBytes(Convert.ToString(checksum, 8).PadLeft(6, '0') + "\0 ").CopyTo(header, 148);
        return header;
    }

    private static string Project(
        string libraryVersion,
        string properties = "<TargetFramework>net11.0</TargetFramework>"
    ) =>
        "<Project Sdk=\"Microsoft.NET.Sdk.Web\"><PropertyGroup><AssemblyName>Altinn.Application</AssemblyName>"
        + $"{properties}</PropertyGroup>"
        + $"<ItemGroup><PackageReference Include=\"Altinn.App.Api\" Version=\"{libraryVersion}\" /></ItemGroup></Project>";

    // A body that never sends more, as a stalled connection would.
    private sealed class StalledStream : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override async ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default
        )
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }

        public override Task<int> ReadAsync(
            byte[] buffer,
            int offset,
            int count,
            CancellationToken cancellationToken
        ) => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override void Flush() { }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    // A stream that counts what is read from it.
    private sealed class CountingStream(Stream inner) : Stream
    {
        public long BytesRead { get; private set; }

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            int read = inner.Read(buffer, offset, count);
            BytesRead += read;
            return read;
        }

        public override async ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default
        )
        {
            int read = await inner.ReadAsync(buffer, cancellationToken);
            BytesRead += read;
            return read;
        }

        public override void Flush() { }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
