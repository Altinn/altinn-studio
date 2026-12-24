using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Claims;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Clients.Interfaces;
using Altinn.Studio.Designer.Configuration;
using Altinn.Studio.Designer.Enums;
using Altinn.Studio.Designer.Factories;
using Altinn.Studio.Designer.Infrastructure.GitRepository;
using Altinn.Studio.Designer.Models;
using Altinn.Studio.Designer.Models.Checkouts;
using Altinn.Studio.Designer.Repository.Models.AppScope;
using Altinn.Studio.Designer.RepositoryClient.Model;
using Altinn.Studio.Designer.Services.Implementation;
using Altinn.Studio.Designer.Services.Interfaces;
using Altinn.Studio.Designer.Services.Interfaces.Checkouts;
using Altinn.Studio.Designer.TypedHttpClients.AltinnStorage;
using Designer.Tests.Mocks;
using Designer.Tests.Utils;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace Designer.Tests.Services;

public class RepositoryServiceTests
{
    private static AppTemplate TestAppTemplate() =>
        new()
        {
            Id = "v8",
            DisplayName = "Altinn App v8",
            RootPath = Path.Combine("..", "..", "..", "..", "..", "..", "..", "App", "template", "v8", "src"),
        };

    [Fact]
    public void GetContents_FindsFolder_ReturnsListOfFileSystemObjects()
    {
        // Arrange
        List<FileSystemObject> expected = new()
        {
            new()
            {
                Name = "App",
                Type = FileSystemObjectType.Dir.ToString(),
                Path = "App",
            },
            new()
            {
                Name = "App.sln",
                Type = FileSystemObjectType.File.ToString(),
                Path = "App.sln",
                Encoding = "Unicode (UTF-8)",
            },
        };

        int expectedCount = 2;

        RepositoryService sut = GetServiceForTest("testUser");

        // Act
        List<FileSystemObject> actual = sut.GetContents("ttd", "apps-test");

        // Assert
        Assert.Equal(expected.First().Type, actual.First().Type);
        Assert.Equal(expectedCount, actual.Count);
    }

    [Fact]
    public void GetContents_FindsFile_ReturnsOneFileSystemObject()
    {
        // Arrange
        List<FileSystemObject> expected = new()
        {
            new()
            {
                Name = "appsettings.json",
                Type = FileSystemObjectType.File.ToString(),
                Path = "App/appsettings.json",
                Encoding = "Unicode (UTF-8)",
            },
        };

        int expectedCount = 1;

        RepositoryService sut = GetServiceForTest("testUser");

        // Act
        List<FileSystemObject> actual = sut.GetContents("ttd", "apps-test", "App/appsettings.json");

        // Assert
        Assert.Equal(expected.First().Type, actual.First().Type);
        Assert.Equal(expectedCount, actual.Count);
    }

    [Fact]
    public void GetContents_LocalCloneOfRepositoryNotAvailable_ReturnsNull()
    {
        // Arrange
        RepositoryService sut = GetServiceForTest("testUser");

        // Act
        List<FileSystemObject> actual = sut.GetContents("ttd", "test-apps");

        // Assert
        Assert.Null(actual);
    }

    [Fact]
    public async Task GetServiceResources_ReadsTheResourceFileInEachResourceFolder()
    {
        // Arrange
        RepositoryService sut = GetServiceForTest("testUser");

        // Act
        List<ServiceResource> resources = await sut.GetServiceResources("ttd", "ttd-resources");

        // Assert
        Assert.Equal(["ttdres1", "ttdres2"], resources.Select(resource => resource.Identifier));
    }

    [Fact]
    public async Task GetServiceResources_ReadsTopLevelResourceFilesAndSkipsHiddenAndNestedFolders()
    {
        // Arrange
        const string Developer = "testUser";
        const string Org = "ttd";
        string repository = TestDataHelper.GenerateTestRepoName("-resources");
        string repositoryPath = TestDataHelper.GetTestDataRepositoryDirectory(Org, repository, Developer);
        WriteResourceFile(repositoryPath, "first/first_resource.json", "first");
        WriteResourceFile(repositoryPath, "second/second_resource.json", "second");
        File.WriteAllText(Path.Join(repositoryPath, "second", "second_policy.xml"), "<Policy />");
        WriteResourceFile(repositoryPath, "top_resource.json", "top");
        WriteResourceFile(repositoryPath, ".hidden/hidden_resource.json", "hidden");
        WriteResourceFile(repositoryPath, "third/nested/nested_resource.json", "nested");
        RepositoryService sut = GetServiceForTest(Developer);

        try
        {
            // Act
            List<ServiceResource> resources = await sut.GetServiceResources(Org, repository);

            // Assert
            Assert.Equal(["first", "second", "top"], resources.Select(resource => resource.Identifier));
        }
        finally
        {
            Directory.Delete(repositoryPath, true);
        }
    }

    [Fact]
    public async Task GetServiceResources_LocalCloneOfRepositoryNotAvailable_ReturnsEmptyList()
    {
        // Arrange
        RepositoryService sut = GetServiceForTest("testUser");

        // Act
        List<ServiceResource> resources = await sut.GetServiceResources("ttd", "missing-resources");

        // Assert
        Assert.Empty(resources);
    }

    [Fact]
    public async Task CreateRepository_TemplateWithoutDockerfileOrDeployment_GivesAnAppWithoutThem()
    {
        string org = "ttd";
        string repositoryName = TestDataHelper.GenerateTestRepoName();
        string developer = "testUser";

        var repositoryDirectory = TestDataHelper.GetTestDataRepositoryDirectory(org, repositoryName, developer);
        var repositoryRemoteDirectory = TestDataHelper.GetTestDataRemoteRepository(org, repositoryName);
        var template = TestAppTemplate();
        string templateCopy = Path.Combine(Path.GetTempPath(), $"template-{Guid.NewGuid():N}");
        CopyDirectory(template.RootPath, templateCopy);
        File.Delete(Path.Combine(templateCopy, "Dockerfile"));
        File.Delete(Path.Combine(templateCopy, ".dockerignore"));
        Directory.Delete(Path.Combine(templateCopy, "deployment"), recursive: true);

        Mock<IAppScopesService> appScopesServiceMock = new();
        appScopesServiceMock
            .Setup(s =>
                s.AddDefaultMaskinportenScopesAsync(It.IsAny<AltinnRepoEditingContext>(), It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(null as AppScopesEntity);
        var repositoryService = GetServiceForTest(developer, appScopesServiceMock: appScopesServiceMock.Object);

        try
        {
            await repositoryService.CreateService(
                org,
                new ServiceConfiguration() { RepositoryName = repositoryName, ServiceName = repositoryName },
                [],
                new AppTemplate
                {
                    Id = template.Id,
                    DisplayName = template.DisplayName,
                    RootPath = templateCopy,
                }
            );

            Assert.False(File.Exists(Path.Combine(repositoryDirectory, "Dockerfile")));
            Assert.False(File.Exists(Path.Combine(repositoryDirectory, ".dockerignore")));
            Assert.False(Directory.Exists(Path.Combine(repositoryDirectory, "deployment")));
            Assert.True(File.Exists(Path.Combine(repositoryDirectory, "App.sln")));
        }
        finally
        {
            // The creation process holds a lock on the files it modifies, as in the test below.
            Thread.Sleep(400);
            Directory.Delete(repositoryDirectory, true);
            Directory.Delete(repositoryRemoteDirectory, true);
            Directory.Delete(templateCopy, true);
        }
    }

    private static void CopyDirectory(string source, string target)
    {
        foreach (string directory in Directory.GetDirectories(source, "*", SearchOption.AllDirectories))
        {
            Directory.CreateDirectory(Path.Combine(target, Path.GetRelativePath(source, directory)));
        }
        Directory.CreateDirectory(target);
        foreach (string file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
        {
            File.Copy(file, Path.Combine(target, Path.GetRelativePath(source, file)));
        }
    }

    [Fact]
    public async Task CreateRepository_DoesNotExists_ShouldCreate()
    {
        string org = "ttd";
        string repositoryName = TestDataHelper.GenerateTestRepoName();
        string developer = "testUser";

        var repositoriesRootDirectory = TestDataHelper.GetTestDataRepositoriesRootDirectory();
        var repositoryDirectory = TestDataHelper.GetTestDataRepositoryDirectory(org, repositoryName, developer);
        var repositoryRemoteDirectory = TestDataHelper.GetTestDataRemoteRepository(org, repositoryName);

        Mock<IAppScopesService> appScopesServiceMock = new();
        appScopesServiceMock
            .Setup(s =>
                s.AddDefaultMaskinportenScopesAsync(It.IsAny<AltinnRepoEditingContext>(), It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(null as AppScopesEntity);

        var repositoryService = GetServiceForTest(developer, appScopesServiceMock: appScopesServiceMock.Object);

        try
        {
            await repositoryService.CreateService(
                org,
                new ServiceConfiguration() { RepositoryName = repositoryName, ServiceName = repositoryName },
                [],
                TestAppTemplate()
            );
            var altinnStudioSettings = await new AltinnGitRepositoryFactory(repositoriesRootDirectory)
                .GetAltinnGitRepository(org, repositoryName, developer)
                .GetAltinnStudioSettings();
            Assert.Equal(AltinnRepositoryType.App, altinnStudioSettings.RepoType);
            Assert.True(altinnStudioSettings.UseNullableReferenceTypes);
            appScopesServiceMock.Verify(
                s =>
                    s.AddDefaultMaskinportenScopesAsync(
                        It.Is<AltinnRepoEditingContext>(context =>
                            context.Org == org && context.Repo == repositoryName && context.Developer == developer
                        ),
                        It.IsAny<CancellationToken>()
                    ),
                Times.Once
            );
        }
        finally
        {
            // We do a sleep here because the creation process holds a lock on the files
            // it modifies. 400ms is the magic number as a result by trial and error.
            Thread.Sleep(400);
            Directory.Delete(repositoryDirectory, true);
            Directory.Delete(repositoryRemoteDirectory, true);
        }
    }

    [Fact]
    public async Task CopyRepository_TargetExistsRemotely_Conflict()
    {
        // Arrange
        string developer = "testUser";
        string org = "ttd";
        string sourceRepository = "apps-test";
        string targetRepository = "existing-repo";

        RepositoryService sut = GetServiceForTest(developer);

        // Act
        Repository actual = await sut.CopyRepository(org, sourceRepository, targetRepository, developer);

        // Assert
        Assert.Equal(HttpStatusCode.Conflict, actual.RepositoryCreatedStatus);
    }

    [Fact]
    public async Task CopyRepository_TargetExistsLocally_InitialCloneMoved()
    {
        // Arrange
        string developer = "testUser";
        string org = "ttd";
        string origRemoteRepo = "apps-test";
        string origRepo = "apps-test-2021";
        string workingRemoteRepositoryName = TestDataHelper.GenerateTestRepoName(origRemoteRepo);
        string targetRepositoryName = TestDataHelper.GenerateTestRepoName(origRepo);
        var workingRemoteDirPath = string.Empty;
        var createdTargetRepoPath = string.Empty;
        try
        {
            workingRemoteDirPath = await TestDataHelper.CopyRemoteRepositoryForTest(
                org,
                origRemoteRepo,
                workingRemoteRepositoryName
            );
            createdTargetRepoPath = await TestDataHelper.CopyRepositoryForTest(
                org,
                origRepo,
                developer,
                targetRepositoryName
            );
            PrepareRemoteTestData(org, workingRemoteRepositoryName);
            TestDataHelper.CleanUpRemoteRepository(org, targetRepositoryName);

            RepositoryService sut = GetServiceForTest(developer);

            // Act
            await sut.CopyRepository(org, workingRemoteRepositoryName, targetRepositoryName, developer);

            // Assert
            string developerClonePath = Path.Combine(
                TestDataHelper.GetTestDataRepositoriesRootDirectory(),
                developer,
                org
            );
            int actualCloneCount = Directory
                .GetDirectories(developerClonePath)
                .Count(d => Path.GetFileName(d).Equals(targetRepositoryName, StringComparison.Ordinal));
            Assert.Equal(1, actualCloneCount);
        }
        finally
        {
            TestDataHelper.CleanUpRemoteRepository(org, targetRepositoryName);
            CleanUpRemoteTestData(org, workingRemoteRepositoryName);
            TestDataHelper.DeleteDirectory(createdTargetRepoPath);
            TestDataHelper.DeleteDirectory(workingRemoteDirPath);
        }
    }

    [Fact]
    public async Task CopyRepository_TargetDoesNotExistsLocally()
    {
        // Arrange
        string developer = "testUser";
        string org = "ttd";
        string origRemoteRepo = "apps-test";
        string workingSourceRepoName = TestDataHelper.GenerateTestRepoName(origRemoteRepo);
        string targetRepository = TestDataHelper.GenerateTestRepoName("apps-test-clone");
        string expectedRepoPath = TestDataHelper.GetTestDataRepositoryDirectory(org, targetRepository, developer);
        var workingRemoteDirPath = string.Empty;

        try
        {
            workingRemoteDirPath = await TestDataHelper.CopyRemoteRepositoryForTest(
                org,
                origRemoteRepo,
                workingSourceRepoName
            );
            PrepareRemoteTestData(org, workingSourceRepoName);

            RepositoryService sut = GetServiceForTest(developer);

            // Act
            await sut.CopyRepository(org, workingSourceRepoName, targetRepository, developer);

            // Assert
            string appMetadataString = TestDataHelper.GetFileFromRepo(
                org,
                targetRepository,
                developer,
                "App/config/applicationmetadata.json"
            );
            string gitConfigString = TestDataHelper.GetFileFromRepo(org, targetRepository, developer, ".git/config");
            string developerClonePath = Path.Combine(
                TestDataHelper.GetTestDataRepositoriesRootDirectory(),
                developer,
                org
            );

            Assert.True(Directory.Exists(expectedRepoPath));
            Assert.Contains($"\"id\": \"ttd/{targetRepository}\"", appMetadataString);
            Assert.Contains($"https://dev.altinn.studio/repos/{org}/{origRemoteRepo}.git", gitConfigString);
            Assert.DoesNotContain(Directory.GetDirectories(developerClonePath), a => a.Contains("_COPY_OF_ORIGIN_"));
        }
        finally
        {
            string path = TestDataHelper.GetTestDataRepositoryDirectory(org, targetRepository, developer);
            TestDataHelper.CleanUpRemoteRepository(org, targetRepository);
            if (Directory.Exists(path))
            {
                Directory.Delete(path, true);
            }

            CleanUpRemoteTestData(org, workingSourceRepoName);
            TestDataHelper.DeleteDirectory(workingRemoteDirPath);
        }
    }

    [Fact]
    public async Task CopyRepository_WithConfigJson_InRoot_UpdatesServiceConfiguration()
    {
        // Arrange
        string developer = "testUser";
        string org = "ttd";
        string sourceWithConfig = TestDataHelper.GenerateTestRepoName("cfg");
        string targetRepository = TestDataHelper.GenerateTestRepoName("clone");
        string workingRemoteDirPath = string.Empty;

        try
        {
            workingRemoteDirPath = await TestDataHelper.CopyRemoteRepositoryForTest(org, "apps-test", sourceWithConfig);
            PrepareRemoteTestData(org, sourceWithConfig);

            string configPath = Path.Combine(workingRemoteDirPath, "config.json");
            File.WriteAllText(
                configPath,
                """
                {
                    "RepositoryName": "should-be-overwritten",
                    "ServiceName": "should-be-overwritten"
                }
                """
            );

            Assert.True(File.Exists(configPath), $"Before copying: config.json missing in source root: {configPath}");

            RepositoryService sut = GetServiceForTest(developer);

            // Act
            await sut.CopyRepository(org, sourceWithConfig, targetRepository, developer);

            string destRepoPath = TestDataHelper.GetTestDataRepositoryDirectory(org, targetRepository, developer);
            string destConfigPath = Path.Combine(destRepoPath, "config.json");
            Assert.True(
                File.Exists(destConfigPath),
                $"After copying: config.json not found in target root: {destConfigPath}"
            );

            string configJson = File.ReadAllText(destConfigPath);

            var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };

            ServiceConfiguration config = System.Text.Json.JsonSerializer.Deserialize<ServiceConfiguration>(
                configJson,
                options
            );

            Assert.NotNull(config);
            Assert.Equal(targetRepository, config.RepositoryName);
            Assert.Equal(targetRepository, config.ServiceName);
        }
        finally
        {
            // Cleanup
            string cloneDir = TestDataHelper.GetTestDataRepositoryDirectory(org, targetRepository, developer);
            TestDataHelper.CleanUpRemoteRepository(org, targetRepository);
            if (Directory.Exists(cloneDir))
            {
                Directory.Delete(cloneDir, true);
            }

            CleanUpRemoteTestData(org, sourceWithConfig);
            TestDataHelper.DeleteDirectory(workingRemoteDirPath);
        }
    }

    [Fact]
    public async Task DeleteRepository_DeletesTheCheckoutAndTheRepositoryInGitea()
    {
        Mock<IRepoCheckout> checkout = new();
        Mock<IGiteaClient> giteaClient = new();
        RepositoryService sut = GetServiceForTest("testUser", checkout.Object, giteaClient: giteaClient.Object);

        await sut.DeleteRepository("ttd", "apps-test");

        AltinnRepoEditingContext context = AltinnRepoEditingContext.FromOrgRepoDeveloper(
            "ttd",
            "apps-test",
            "testUser"
        );
        checkout.Verify(c => c.Delete(context, It.IsAny<CancellationToken>()), Times.Once);
        giteaClient.Verify(g => g.DeleteRepository("ttd", "apps-test"), Times.Once);
    }

    [Fact]
    public async Task CreateRepository_WhenItCannotBeShared_DeletesTheRepositoryAndThrows()
    {
        string repositoryName = TestDataHelper.GenerateTestRepoName();
        Mock<IRepoCheckout> checkout = new();
        checkout
            .Setup(c =>
                c.Share(
                    It.IsAny<AltinnAuthenticatedRepoEditingContext>(),
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(new ShareResult.Rejected("protected branch"));
        checkout
            .Setup(c => c.Edit<IAppFiles>(It.IsAny<AltinnRepoEditingContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                (AltinnRepoEditingContext repo, CancellationToken _) => TestFiles.Edit(TestFiles.Open<IAppFiles>(repo))
            );
        string checkoutPath = TestDataHelper.GetTestDataRepositoryDirectory("ttd", repositoryName, "testUser");
        Directory.CreateDirectory(checkoutPath);
        RepositoryService sut = GetServiceForTest("testUser", checkout.Object);
        try
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                sut.CreateService(
                    "ttd",
                    new ServiceConfiguration { RepositoryName = repositoryName, ServiceName = repositoryName },
                    [],
                    TestAppTemplate()
                )
            );
        }
        finally
        {
            TestDataHelper.DeleteDirectory(checkoutPath);
        }

        checkout.Verify(c => c.Delete(It.IsAny<AltinnRepoEditingContext>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task CreateRepository_WithOneTemplate_AppliesTemplateOnce()
    {
        // Arrange
        string org = "ttd";
        string repositoryName = TestDataHelper.GenerateTestRepoName();
        string developer = "testUser";
        string templateOwner = "als";
        string templateId = "test-template";

        var repositoryDirectory = TestDataHelper.GetTestDataRepositoryDirectory(org, repositoryName, developer);
        var repositoryRemoteDirectory = TestDataHelper.GetTestDataRemoteRepository(org, repositoryName);

        Mock<ICustomTemplateService> customTemplateServiceMock = new();
        customTemplateServiceMock
            .Setup(m => m.ApplyTemplateToRepository(templateOwner, templateId, FilesOf(org, repositoryName, developer)))
            .Returns(Task.CompletedTask);

        var repositoryService = GetServiceForTest(
            developer,
            customTemplateServiceMock: customTemplateServiceMock.Object
        );

        try
        {
            var serviceConfig = new ServiceConfiguration
            {
                RepositoryName = repositoryName,
                ServiceName = repositoryName,
            };

            var templates = new List<CustomTemplateReference>
            {
                new() { Owner = templateOwner, Id = templateId },
            };

            // Act
            await repositoryService.CreateService(org, serviceConfig, templates, TestAppTemplate());

            // Assert
            customTemplateServiceMock.Verify(
                m => m.ApplyTemplateToRepository(templateOwner, templateId, FilesOf(org, repositoryName, developer)),
                Times.Once
            );
        }
        finally
        {
            Thread.Sleep(400);
            TestDataHelper.DeleteDirectory(repositoryDirectory);
            TestDataHelper.DeleteDirectory(repositoryRemoteDirectory);
        }
    }

    [Fact]
    public async Task CreateRepository_WithMultipleTemplates_AppliesEachTemplateOnce()
    {
        // Arrange
        string org = "ttd";
        string repositoryName = TestDataHelper.GenerateTestRepoName();
        string developer = "testUser";

        var repositoryDirectory = TestDataHelper.GetTestDataRepositoryDirectory(org, repositoryName, developer);
        var repositoryRemoteDirectory = TestDataHelper.GetTestDataRemoteRepository(org, repositoryName);

        Mock<ICustomTemplateService> customTemplateServiceMock = new();
        customTemplateServiceMock
            .Setup(m =>
                m.ApplyTemplateToRepository(
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    FilesOf(org, repositoryName, developer)
                )
            )
            .Returns(Task.CompletedTask);

        var repositoryService = GetServiceForTest(
            developer,
            customTemplateServiceMock: customTemplateServiceMock.Object
        );

        try
        {
            var serviceConfig = new ServiceConfiguration
            {
                RepositoryName = repositoryName,
                ServiceName = repositoryName,
            };

            var templates = new List<CustomTemplateReference>
            {
                new() { Owner = "als", Id = "template-1" },
                new() { Owner = "als", Id = "template-2" },
                new() { Owner = "custom-org", Id = "template-3" },
            };

            // Act
            await repositoryService.CreateService(org, serviceConfig, templates, TestAppTemplate());

            // Assert
            customTemplateServiceMock.Verify(
                m => m.ApplyTemplateToRepository("als", "template-1", FilesOf(org, repositoryName, developer)),
                Times.Once
            );
            customTemplateServiceMock.Verify(
                m => m.ApplyTemplateToRepository("als", "template-2", FilesOf(org, repositoryName, developer)),
                Times.Once
            );
            customTemplateServiceMock.Verify(
                m => m.ApplyTemplateToRepository("custom-org", "template-3", FilesOf(org, repositoryName, developer)),
                Times.Once
            );
            customTemplateServiceMock.Verify(
                m => m.ApplyTemplateToRepository(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<IAppFiles>()),
                Times.Exactly(3)
            );
        }
        finally
        {
            Thread.Sleep(400);
            TestDataHelper.DeleteDirectory(repositoryDirectory);
            TestDataHelper.DeleteDirectory(repositoryRemoteDirectory);
        }
    }

    [Fact]
    public async Task CreateRepository_WithNoTemplates_DoesNotApplyTemplates()
    {
        // Arrange
        string org = "ttd";
        string repositoryName = TestDataHelper.GenerateTestRepoName();
        string developer = "testUser";

        var repositoryDirectory = TestDataHelper.GetTestDataRepositoryDirectory(org, repositoryName, developer);
        var repositoryRemoteDirectory = TestDataHelper.GetTestDataRemoteRepository(org, repositoryName);

        Mock<ICustomTemplateService> customTemplateServiceMock = new();

        var repositoryService = GetServiceForTest(
            developer,
            customTemplateServiceMock: customTemplateServiceMock.Object
        );

        try
        {
            var serviceConfig = new ServiceConfiguration
            {
                RepositoryName = repositoryName,
                ServiceName = repositoryName,
            };

            // Act
            await repositoryService.CreateService(org, serviceConfig, [], TestAppTemplate());

            // Assert
            customTemplateServiceMock.Verify(
                m => m.ApplyTemplateToRepository(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<IAppFiles>()),
                Times.Never
            );
        }
        finally
        {
            Thread.Sleep(400);
            TestDataHelper.DeleteDirectory(repositoryDirectory);
            TestDataHelper.DeleteDirectory(repositoryRemoteDirectory);
        }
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

        // Setup for the access token retrieval - TODO: remove when httpContextAccessor is removed from the service
        var authTicket = new AuthenticationTicket(principal, "TestScheme");
        authTicket.Properties.StoreTokens([
            new AuthenticationToken { Name = "access_token", Value = "test-access-token" },
        ]);

        var authResult = AuthenticateResult.Success(authTicket);

        var authServiceMock = new Mock<IAuthenticationService>();
        authServiceMock
            .Setup(x => x.AuthenticateAsync(It.IsAny<HttpContext>(), It.IsAny<string>()))
            .ReturnsAsync(authResult);

        var serviceProviderMock = new Mock<IServiceProvider>();
        serviceProviderMock.Setup(x => x.GetService(typeof(IAuthenticationService))).Returns(authServiceMock.Object);

        c.RequestServices = serviceProviderMock.Object;

        return c;
    }

    private static void PrepareRemoteTestData(string org, string app)
    {
        string remoteRepoPath = TestDataHelper.GetTestDataRemoteRepository(org, app);
        string configPath = Path.Combine(remoteRepoPath, "gitconfig");
        string newPath = Path.Combine(remoteRepoPath, ".git");

        if (!File.Exists(newPath))
        {
            Directory.CreateDirectory(Path.Combine(remoteRepoPath, ".git"));
            if (File.Exists(configPath))
            {
                File.Copy(configPath, newPath + Path.DirectorySeparatorChar + "config");
            }
        }
    }

    private static void WriteResourceFile(string repositoryPath, string relativePath, string identifier)
    {
        string filePath = Path.Join(repositoryPath, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(filePath));
        File.WriteAllText(filePath, $$"""{ "identifier": "{{identifier}}" }""");
    }

    private static void CleanUpRemoteTestData(string org, string app)
    {
        string remoteRepoPath = TestDataHelper.GetTestDataRemoteRepository(org, app);
        string gitFolder = Path.Combine(remoteRepoPath, ".git");
        if (Directory.Exists(gitFolder))
        {
            Directory.Delete(gitFolder, true);
        }
    }

    private static IAppFiles FilesOf(string org, string repo, string developer) =>
        It.Is<IAppFiles>(files =>
            files.EditingContext == AltinnRepoEditingContext.FromOrgRepoDeveloper(org, repo, developer)
        );

    private static RepositoryService GetServiceForTest(
        string developer,
        IRepoCheckout checkout = null,
        ICustomTemplateService customTemplateServiceMock = null,
        IAppScopesService appScopesServiceMock = null,
        IGiteaClient giteaClient = null
    )
    {
        HttpContext ctx = GetHttpContextForTestUser(developer);

        Mock<IHttpContextAccessor> httpContextAccessorMock = new();
        httpContextAccessorMock.Setup(s => s.HttpContext).Returns(ctx);

        checkout ??= new IRepoCheckoutMock();
        customTemplateServiceMock ??= new Mock<ICustomTemplateService>().Object;
        string unitTestFolder = Path.GetDirectoryName(
            new Uri(typeof(RepositoryServiceTests).Assembly.Location).LocalPath
        );
        ServiceRepositorySettings repoSettings = new()
        {
            RepositoryLocation =
                Path.Combine(unitTestFolder, "..", "..", "..", "_TestData", "Repositories")
                + Path.DirectorySeparatorChar,
        };

        AltinnGitRepositoryFactory altinnGitRepositoryFactory = new(
            TestDataHelper.GetTestDataRepositoriesRootDirectory()
        );

        GeneralSettings generalSettings = new()
        {
            TemplateLocation = @"../../../../../../../App/template",
            DefaultAppTemplate = "v8",
        };

        PlatformSettings platformSettings = new() { AppClusterUrlPattern = "https://{org}.{appPrefix}.{hostName}" };

        EnvironmentsService environmentsService = new(
            new HttpClient(),
            generalSettings,
            platformSettings,
            new Mock<IMemoryCache>().Object,
            new Mock<ILogger<EnvironmentsService>>().Object
        );

        AltinnStorageAppMetadataClient altinnStorageAppMetadataClient = new(
            new HttpClient(),
            environmentsService,
            new PlatformSettings(),
            new Mock<ILogger<AltinnStorageAppMetadataClient>>().Object
        );

        IGiteaClient giteaClientMock = giteaClient ?? new IGiteaClientMock();
        ApplicationMetadataService applicationInformationService = new(
            new Mock<ILogger<ApplicationMetadataService>>().Object,
            altinnStorageAppMetadataClient,
            altinnGitRepositoryFactory,
            httpContextAccessorMock.Object,
            giteaClientMock,
            new AppVersionService(altinnGitRepositoryFactory)
        );

        ISchemaModelService schemaModelServiceMock = new Mock<ISchemaModelService>().Object;
        Mock<ILogger<GiteaContentLibraryService>> loggerMock = new();
        IOptionsService optionsService = new OptionsService(
            altinnGitRepositoryFactory,
            new GiteaContentLibraryService(giteaClientMock, loggerMock.Object)
        );

        TextsService textsService = new(
            altinnGitRepositoryFactory,
            applicationInformationService,
            optionsService,
            new AppVersionService(altinnGitRepositoryFactory)
        );

        IResourceRegistry resourceRegistryService = new Mock<IResourceRegistry>().Object;
        IAuthorizationPolicyService authorizationPolicyServiceMock = new Mock<IAuthorizationPolicyService>().Object;
        appScopesServiceMock ??= new Mock<IAppScopesService>().Object;

        RepositoryService service = new(
            repoSettings,
            generalSettings,
            httpContextAccessorMock.Object,
            giteaClientMock,
            checkout,
            new Mock<ILogger<RepositoryService>>().Object,
            applicationInformationService,
            textsService,
            resourceRegistryService,
            customTemplateServiceMock,
            authorizationPolicyServiceMock,
            appScopesServiceMock
        );

        return service;
    }
}
