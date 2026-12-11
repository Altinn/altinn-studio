using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using Altinn.Studio.Designer.RepositoryClient.Model;
using Designer.Tests.Fixtures;
using Newtonsoft.Json;
using Xunit;

namespace Designer.Tests.StudioOidcGiteaIntegrationTests.RepositoryController;

public class SearchStudioOidcTests : StudioOidcGiteaIntegrationTestsBase<SearchStudioOidcTests>
{
    private const int PageSize = 5;

    public SearchStudioOidcTests(
        StudioOidcGiteaWebAppApplicationFactoryFixture<Program> factory,
        StudioOidcGiteaFixture giteaFixture,
        StudioOidcSharedDesignerHttpClientProvider sharedDesignerHttpClientProvider
    )
        : base(factory, giteaFixture, sharedDesignerHttpClientProvider) { }

    [Fact]
    public async Task Search_WithExcludeNonAppRepos_LeavesOutTheSharedRepositoriesAndKeepsEveryApp()
    {
        string org = $"search-{Guid.NewGuid():N}"[..20];
        int orgId = await CreateOrg(org);
        string[] apps = [.. Enumerable.Range(1, 8).Select(number => $"app-{number}"), $"{org}-resources-old"];
        foreach (string repository in apps.Concat([$"{org}-content", $"{org}-datamodels", $"{org}-resources"]))
        {
            await CreateRepository(org, repository);
        }

        SearchResults allRepositories = await Search($"uId={orgId}&page=1&limit={PageSize}&sortBy=alpha");
        SearchResults[] pages =
        [
            await Search($"uId={orgId}&page=1&limit={PageSize}&sortBy=alpha&excludeNonAppRepos=true"),
            await Search($"uId={orgId}&page=2&limit={PageSize}&sortBy=alpha&excludeNonAppRepos=true"),
            await Search($"uId={orgId}&page=3&limit={PageSize}&sortBy=alpha&excludeNonAppRepos=true"),
        ];

        Assert.Equal(12, allRepositories.TotalCount);
        Assert.All(pages, page => Assert.Equal(apps.Length, page.TotalCount));
        Assert.All(pages, page => Assert.Equal(3, page.TotalPages));
        Assert.Equal(["app-1", "app-2", "app-3", "app-4", "app-5"], Names(pages[0]));
        Assert.Equal(["app-6", "app-7", "app-8"], Names(pages[1]));
        Assert.Equal([$"{org}-resources-old"], Names(pages[2]));
    }

    [Fact]
    public async Task Search_LeavesOutArchivedRepositories()
    {
        (string org, int orgId) = await CreateOrgWithArchivedRepositories();

        SearchResults allRepositories = await Search($"uId={orgId}&page=1&limit={PageSize}&sortBy=alpha");
        SearchResults apps = await Search($"uId={orgId}&page=1&limit={PageSize}&sortBy=alpha&excludeNonAppRepos=true");

        Assert.Equal(2, allRepositories.TotalCount);
        Assert.Equal(["app-1", $"{org}-content"], Names(allRepositories));
        Assert.Equal(1, apps.TotalCount);
        Assert.Equal(["app-1"], Names(apps));
    }

    [Fact]
    public async Task Search_WithIncludeArchived_ReturnsArchivedRepositoriesMarkedAsArchived()
    {
        (string org, int orgId) = await CreateOrgWithArchivedRepositories();

        SearchResults allRepositories = await Search(
            $"uId={orgId}&page=1&limit={PageSize}&sortBy=alpha&includeArchived=true"
        );
        SearchResults apps = await Search(
            $"uId={orgId}&page=1&limit={PageSize}&sortBy=alpha&excludeNonAppRepos=true&includeArchived=true"
        );

        Assert.Equal(4, allRepositories.TotalCount);
        Assert.Equal(["app-1", "app-2", $"{org}-content", $"{org}-datamodels"], Names(allRepositories));
        Assert.Equal(2, apps.TotalCount);
        Assert.Equal(["app-1", "app-2"], Names(apps));
        Assert.Equal([false, true], apps.Data.Select(repository => repository.IsArchived).ToList());
    }

    private async Task<(string Org, int OrgId)> CreateOrgWithArchivedRepositories()
    {
        string org = $"search-{Guid.NewGuid():N}"[..20];
        int orgId = await CreateOrg(org);
        foreach (string repository in new[] { "app-1", "app-2", $"{org}-content", $"{org}-datamodels" })
        {
            await CreateRepository(org, repository);
        }
        await ArchiveRepository(org, "app-2");
        await ArchiveRepository(org, $"{org}-datamodels");
        return (org, orgId);
    }

    private async Task<SearchResults> Search(string query)
    {
        using HttpResponseMessage response = await HttpClient.GetAsync($"designer/api/repos/search?{query}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonConvert.DeserializeObject<SearchResults>(await response.Content.ReadAsStringAsync());
    }

    private async Task<int> CreateOrg(string org)
    {
        using HttpResponseMessage response = await GiteaFixture.GiteaClient.Value.PostAsJsonAsync(
            "orgs",
            new { username = org, visibility = "public" }
        );
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        JsonElement created = await response.Content.ReadFromJsonAsync<JsonElement>();
        return created.GetProperty("id").GetInt32();
    }

    private async Task CreateRepository(string org, string repository)
    {
        using HttpResponseMessage response = await GiteaFixture.GiteaClient.Value.PostAsJsonAsync(
            $"orgs/{org}/repos",
            new { name = repository, @private = false }
        );
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    private async Task ArchiveRepository(string org, string repository)
    {
        using HttpResponseMessage response = await GiteaFixture.GiteaClient.Value.PatchAsJsonAsync(
            $"repos/{org}/{repository}",
            new { archived = true }
        );
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static List<string> Names(SearchResults page) => page.Data.Select(repository => repository.Name).ToList();
}
