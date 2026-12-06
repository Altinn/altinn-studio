using System;
using System.Collections.Generic;
using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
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

    public ReleaseAcceptorTests()
    {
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

        _gitea.Verify(g => g.GetArchiveAsync(Org, App, Commit, It.IsAny<CancellationToken>()), Times.Once);
        _gitea.VerifyNoOtherCalls();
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
        Assert.Equal("replicaCount", problem.Values["name"]);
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

        var version = Assert.IsType<AcceptedRelease.OnRuntimeVersion>(await Accept());

        Assert.Equal(9, version.RuntimeVersion.Number);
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

    [Fact]
    public async Task Accept_AcceptsAGitAttributesFileThatOnlyUnsetsTheAttributes()
    {
        _files["App/App.csproj"] = Project("9.0.0");
        _files[".gitattributes"] = "* text=auto\nApp/App.csproj -export-ignore !export-subst\n";

        Assert.IsType<AcceptedRelease.OnRuntimeVersion>(await Accept());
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

    [Fact]
    public async Task Accept_ReadsOnlyRegularFiles()
    {
        _entries.Add(new PaxTarEntry(TarEntryType.SymbolicLink, "app/App/App.csproj") { LinkName = "../other.csproj" });
        _entries.Add(new PaxTarEntry(TarEntryType.HardLink, "app/App/Other.csproj") { LinkName = "app/x.csproj" });

        Assert.IsType<AcceptedRelease.WithoutRuntimeVersion>(await Accept());
    }

    [Fact]
    public async Task Accept_DoesNotReadAPathThatLeavesTheApp()
    {
        _entries.Add(File("app/../App/App.csproj", Project("9.0.0")));

        Assert.IsType<AcceptedRelease.WithoutRuntimeVersion>(await Accept());
    }

    private Task<AcceptedRelease> Accept() =>
        new ReleaseAcceptor(_gitea.Object, Contract).Accept(Org, App, Commit, CancellationToken.None);

    // The archive Gitea makes, with the repository in a folder of its name.
    private MemoryStream Archive()
    {
        using var tar = new MemoryStream();
        using (var writer = new TarWriter(tar, TarEntryFormat.Pax, leaveOpen: true))
        {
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

        return Gzip(tar.ToArray());
    }

    private static PaxTarEntry File(string name, string content) =>
        new(TarEntryType.RegularFile, name) { DataStream = new MemoryStream(Encoding.UTF8.GetBytes(content)) };

    private static MemoryStream Gzip(byte[] tar)
    {
        var archive = new MemoryStream();
        using (var gzip = new GZipStream(archive, CompressionLevel.Fastest, leaveOpen: true))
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

    private static string Project(string libraryVersion) =>
        $"<Project Sdk=\"Microsoft.NET.Sdk.Web\"><ItemGroup><PackageReference Include=\"Altinn.App.Api\" Version=\"{libraryVersion}\" /></ItemGroup></Project>";
}
