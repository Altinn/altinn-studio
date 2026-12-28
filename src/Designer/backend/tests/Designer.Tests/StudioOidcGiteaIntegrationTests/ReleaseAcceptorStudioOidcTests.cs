using System;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Studio.Common.Domain.App;
using Altinn.Studio.Designer.Clients.Implementations;
using Altinn.Studio.Designer.Configuration;
using Altinn.Studio.Designer.Filters.Deployments;
using Altinn.Studio.Designer.Services.Implementation;
using Altinn.Studio.Designer.Services.Models;
using Designer.Tests.Fixtures;
using Designer.Tests.Utils;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Designer.Tests.StudioOidcGiteaIntegrationTests;

// Gitea makes the archive with git archive, which honours export-ignore and export-subst. The build clones the
// commit, which does not, so a release whose .gitattributes uses them is refused.
public class ReleaseAcceptorStudioOidcTests : StudioOidcGiteaIntegrationTestsBase<ReleaseAcceptorStudioOidcTests>
{
    private const string Project =
        "<Project><PropertyGroup><TargetFramework>net11.0</TargetFramework><AssemblyName>Altinn.Application</AssemblyName></PropertyGroup>"
        + "<ItemGroup><PackageReference Include=\"Altinn.App.Api\" Version=\"9.0.0\" /></ItemGroup></Project>";

    private static readonly AppContract _contract = Altinn.Studio.Common.AppContractResources.Read(
        typeof(ReleaseAcceptor).Assembly
    );

    public ReleaseAcceptorStudioOidcTests(
        StudioOidcGiteaWebAppApplicationFactoryFixture<Program> factory,
        StudioOidcGiteaFixture giteaFixture,
        StudioOidcSharedDesignerHttpClientProvider sharedDesignerHttpClientProvider
    )
        : base(factory, giteaFixture, sharedDesignerHttpClientProvider) { }

    [Fact]
    public async Task Accept_ReadsTheArchiveOfARealGitea()
    {
        (string repository, string commit) = await CreateRepository(("App/App.csproj", Project));

        var release = Assert.IsType<AcceptedRelease.OnRuntimeVersion>(await Accept(repository, commit));

        Assert.Equal(9, release.RuntimeVersion.Number);
    }

    [Fact]
    public async Task Accept_AcceptsTheCommitTheBranchNamesInARealGitea()
    {
        (string repository, string commit) = await CreateRepository(("App/App.csproj", Project));
        using JsonDocument repo = JsonDocument.Parse(
            await GiteaFixture.GiteaClient.Value.GetStringAsync($"repos/{GiteaConstants.TestOrgUsername}/{repository}")
        );
        string branch = repo.RootElement.GetProperty("default_branch").GetString();

        AcceptedCommit accepted = await AcceptCommit(repository, branch);

        Assert.Equal(commit, accepted.Commit);
    }

    [Theory]
    [InlineData("App/App.csproj export-ignore\n", "export-ignore")]
    [InlineData("App/App.csproj export-subst\n", "export-subst")]
    public async Task Accept_RefusesAnExportAttributeInARealGitea(string attributes, string attribute)
    {
        (string repository, string commit) = await CreateRepository(
            ("App/App.csproj", Project),
            (".gitattributes", attributes)
        );

        var ex = await Assert.ThrowsAsync<ReleaseRefusedException>(() => Accept(repository, commit));

        Assert.Equal(ReleaseErrorCodes.RuntimeVersionUnclear, ex.Code);
        ReleaseProblem problem = Assert.Single(ex.Problems);
        Assert.Equal("ExportAttribute", problem.Kind);
        Assert.Equal(".gitattributes", problem.Values["file"]);
        Assert.Equal(attribute, problem.Values["attribute"]);
    }

    private async Task<AcceptedRelease> Accept(string repository, string commit) =>
        (await AcceptCommit(repository, commit)).Release;

    private Task<AcceptedCommit> AcceptCommit(string repository, string targetCommitish)
    {
        var gitea = new GiteaClient(
            new ServiceRepositorySettings(),
            Mock.Of<IHttpContextAccessor>(),
            new MemoryCache(new MemoryCacheOptions()),
            NullLogger<GiteaClient>.Instance,
            GiteaFixture.GiteaClient.Value
        );
        return new ReleaseAcceptor(gitea, _contract).Accept(
            GiteaConstants.TestOrgUsername,
            repository,
            targetCommitish,
            CancellationToken.None
        );
    }

    // A repository in the test organization with these files, and the SHA of the commit that adds them.
    private async Task<(string Repository, string Commit)> CreateRepository(
        params (string Path, string Content)[] files
    )
    {
        HttpClient gitea = GiteaFixture.GiteaClient.Value;
        string repository = TestDataHelper.GenerateTestRepoName("-release");
        using HttpResponseMessage created = await gitea.PostAsJsonAsync(
            $"orgs/{GiteaConstants.TestOrgUsername}/repos",
            new { name = repository, auto_init = true }
        );
        created.EnsureSuccessStatusCode();

        using HttpResponseMessage changed = await gitea.PostAsJsonAsync(
            $"repos/{GiteaConstants.TestOrgUsername}/{repository}/contents",
            new
            {
                message = "Add the app's files",
                files = files.Select(file => new
                {
                    operation = "create",
                    path = file.Path,
                    content = Convert.ToBase64String(Encoding.UTF8.GetBytes(file.Content)),
                }),
            }
        );
        changed.EnsureSuccessStatusCode();
        using JsonDocument response = JsonDocument.Parse(await changed.Content.ReadAsStringAsync());
        return (repository, response.RootElement.GetProperty("commit").GetProperty("sha").GetString());
    }
}
