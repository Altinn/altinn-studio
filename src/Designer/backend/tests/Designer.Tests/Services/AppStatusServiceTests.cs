using System;
using System.IO;
using System.Threading.Tasks;
using Altinn.Platform.Storage.Interface.Enums;
using Altinn.Studio.Designer.Exceptions.SourceControl;
using Altinn.Studio.Designer.Factories;
using Altinn.Studio.Designer.Models;
using Altinn.Studio.Designer.Models.Dto;
using Altinn.Studio.Designer.Services.Implementation;
using Altinn.Studio.Designer.Services.Interfaces;
using Altinn.Studio.Designer.TypedHttpClients.Exceptions;
using Designer.Tests.Utils;
using LibGit2Sharp;
using Moq;
using Xunit;

namespace Designer.Tests.Services;

public class AppStatusServiceTests : IDisposable
{
    private const string Org = "ttd";
    private const string Developer = "testUser";
    private const string Branch = "master";
    private const string FilePath = "App/config/applicationmetadata.json";

    private const string Committed = """
        {
          "id": "ttd/app",
          "status": "UnderDevelopment"
        }

        """;

    private readonly string _repo = TestDataHelper.GenerateTestRepoName();
    private readonly string _repoPath;
    private readonly AltinnAuthenticatedRepoEditingContext _context;
    private readonly Mock<ISourceControl> _sourceControl = new();
    private readonly Mock<IBranchService> _branchService = new();
    private readonly Mock<IApplicationMetadataService> _applicationMetadataService = new();
    private readonly AppStatusService _service;

    public AppStatusServiceTests()
    {
        _repoPath = TestDataHelper.CreateEmptyRepositoryForTest(Org, _repo, Developer);
        _context = AltinnAuthenticatedRepoEditingContext.FromOrgRepoDeveloperToken(Org, _repo, Developer, "token");
        _sourceControl
            .Setup(s => s.GetCurrentBranch(It.IsAny<AltinnRepoEditingContext>()))
            .Returns(new CurrentBranchInfo { BranchName = Branch });
        _sourceControl
            .Setup(s => s.GetCommittedFileContent(It.IsAny<AltinnRepoEditingContext>(), FilePath))
            .Returns(Committed);
        _service = new AppStatusService(
            _sourceControl.Object,
            _branchService.Object,
            _applicationMetadataService.Object,
            new AltinnGitRepositoryFactory(TestDataHelper.GetTestDataRepositoriesRootDirectory())
        );
    }

    public void Dispose()
    {
        TestDataHelper.DeleteAppRepository(Org, _repo, Developer);
    }

    [Fact]
    public async Task SetAppStatus_WithoutUncommittedChanges_CommitsAndPushesTheStatus()
    {
        WriteWorkingFile(Committed);

        await _service.SetAppStatus(_context, AppStatus.Completed, otherChanges: null);

        Assert.Equal(
            """
            {
              "id": "ttd/app",
              "status": "Completed"
            }

            """,
            ReadWorkingFile()
        );
        _sourceControl.Verify(s => s.CommitAndPushFile(_context, Branch, FilePath, "Set app status to Completed"));
    }

    [Fact]
    public async Task SetAppStatus_WhenOnlyTheStatusIsUncommitted_CommitsTheNewStatus()
    {
        WriteWorkingFile(Committed.Replace("UnderDevelopment", "Completed"));

        await _service.SetAppStatus(_context, AppStatus.UnderDevelopment, otherChanges: null);

        Assert.Equal(Committed, ReadWorkingFile());
        _sourceControl.Verify(s => s.CommitAndPushFile(_context, Branch, FilePath, It.IsAny<string>()));
    }

    [Fact]
    public async Task SetAppStatus_WithOtherUncommittedChanges_RefusesWithoutChangingAnything()
    {
        string working = WithOtherChange(Committed);
        WriteWorkingFile(working);

        await Assert.ThrowsAsync<OtherAppMetadataChangesException>(() =>
            _service.SetAppStatus(_context, AppStatus.Completed, otherChanges: null)
        );

        Assert.Equal(working, ReadWorkingFile());
        _sourceControl.Verify(
            s =>
                s.CommitAndPushFile(
                    It.IsAny<AltinnAuthenticatedRepoEditingContext>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<string>()
                ),
            Times.Never
        );
    }

    [Fact]
    public async Task SetAppStatus_IncludingOtherChanges_CommitsThemWithTheStatus()
    {
        WriteWorkingFile(WithOtherChange(Committed));

        await _service.SetAppStatus(_context, AppStatus.Completed, OtherAppMetadataChanges.Include);

        Assert.Equal(WithOtherChange(Committed).Replace("UnderDevelopment", "Completed"), ReadWorkingFile());
        _sourceControl.Verify(s => s.CommitAndPushFile(_context, Branch, FilePath, It.IsAny<string>()));
    }

    [Fact]
    public async Task SetAppStatus_DiscardingOtherChanges_CommitsOnlyTheStatus()
    {
        WriteWorkingFile(WithOtherChange(Committed));

        await _service.SetAppStatus(_context, AppStatus.Completed, OtherAppMetadataChanges.Discard);

        Assert.Equal(Committed.Replace("UnderDevelopment", "Completed"), ReadWorkingFile());
        _sourceControl.Verify(s => s.CommitAndPushFile(_context, Branch, FilePath, It.IsAny<string>()));
    }

    [Fact]
    public async Task SetAppStatus_WhenTheFileIsNotCommittedYet_CommitsIt()
    {
        _sourceControl
            .Setup(s => s.GetCommittedFileContent(It.IsAny<AltinnRepoEditingContext>(), FilePath))
            .Returns((string)null);
        WriteWorkingFile(WithOtherChange(Committed));

        await _service.SetAppStatus(_context, AppStatus.Completed, otherChanges: null);

        _sourceControl.Verify(s => s.CommitAndPushFile(_context, Branch, FilePath, It.IsAny<string>()));
    }

    [Fact]
    public async Task SetAppStatus_WhenSomeoneElsePushedFirst_CombinesAndPublishes()
    {
        WriteWorkingFile(Committed);
        _sourceControl
            .Setup(s => s.CommitAndPushFile(_context, Branch, FilePath, It.IsAny<string>()))
            .Throws(new NonFastForwardException("remote advanced"));

        await _service.SetAppStatus(_context, AppStatus.Completed, otherChanges: null);

        _branchService.Verify(b => b.CombineWithRemoteAndPublish(_context, Branch));
    }

    [Fact]
    public async Task GetCommittedAppStatus_ReadsTheRemoteBranchThatIsCheckedOut()
    {
        _applicationMetadataService
            .Setup(s => s.GetApplicationMetadataJsonFromSpecificReference(Org, _repo, Branch))
            .ReturnsAsync("""{ "status": "Completed" }""");

        Assert.Equal(AppStatus.Completed, await _service.GetCommittedAppStatus(_context.RepoEditingContext));
    }

    [Fact]
    public async Task GetCommittedAppStatus_WhenTheRemoteBranchHasNoFile_ReturnsNull()
    {
        _applicationMetadataService
            .Setup(s => s.GetApplicationMetadataJsonFromSpecificReference(Org, _repo, Branch))
            .ThrowsAsync(new NotFoundHttpRequestException("There is no ApplicationMetadata file in repo."));

        Assert.Null(await _service.GetCommittedAppStatus(_context.RepoEditingContext));
    }

    private static string WithOtherChange(string json) =>
        json.Replace(
            "\"id\": \"ttd/app\",",
            "\"id\": \"ttd/app\",\n  \"copyInstanceSettings\": {\n    \"enabled\": true\n  },"
        );

    private void WriteWorkingFile(string content)
    {
        string path = Path.Join(_repoPath, FilePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    private string ReadWorkingFile() => File.ReadAllText(Path.Join(_repoPath, FilePath)).ReplaceLineEndings("\n");
}
