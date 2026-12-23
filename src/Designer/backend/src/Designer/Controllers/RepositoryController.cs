using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;
using Altinn.Studio.Designer.Clients.Interfaces;
using Altinn.Studio.Designer.Configuration;
using Altinn.Studio.Designer.Enums;
using Altinn.Studio.Designer.Exceptions.CustomTemplate;
using Altinn.Studio.Designer.Filters;
using Altinn.Studio.Designer.Filters.Git;
using Altinn.Studio.Designer.Helpers;
using Altinn.Studio.Designer.Hubs.Sync;
using Altinn.Studio.Designer.Infrastructure.ApiKeyAuth;
using Altinn.Studio.Designer.Models;
using Altinn.Studio.Designer.Models.Checkouts;
using Altinn.Studio.Designer.Models.Dto;
using Altinn.Studio.Designer.RepositoryClient.Model;
using Altinn.Studio.Designer.Services.Interfaces;
using Altinn.Studio.Designer.Services.Interfaces.Checkouts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using RepositoryModel = Altinn.Studio.Designer.RepositoryClient.Model.Repository;

namespace Altinn.Studio.Designer.Controllers;

/// <summary>
/// This is the API controller for functionality related to repositories.
/// </summary>
/// <remarks>
/// Initializes a new instance of the <see cref="RepositoryController"/> class.
/// </remarks>
[ApiController]
[Authorize]
[AutoValidateAntiforgeryToken]
[Route("designer/api/repos")]
public class RepositoryController : ControllerBase
{
    private readonly IGiteaClient _giteaClient;
    private readonly IRepoCheckout _checkout;
    private readonly IRepository _repository;
    private readonly IHubContext<SyncHub, ISyncClient> _syncHub;
    private readonly IAppTemplateCatalog _appTemplateCatalog;
    private readonly IAppRepositorySearchService _appRepositorySearchService;

    /// <summary>
    /// This is the API controller for functionality related to repositories.
    /// </summary>
    /// <remarks>
    /// Initializes a new instance of the <see cref="RepositoryController"/> class.
    /// </remarks>
    /// <param name="giteaClient">the gitea client</param>
    /// <param name="checkout">the developer's checkouts of repositories</param>
    /// <param name="repository">the repository control</param>
    /// <param name="syncHub">websocket syncHub</param>
    /// <param name="appTemplateCatalog">the available app scaffolds</param>
    /// <param name="appRepositorySearchService">the search for the repositories that hold apps</param>
    public RepositoryController(
        IGiteaClient giteaClient,
        IRepoCheckout checkout,
        IRepository repository,
        IHubContext<SyncHub, ISyncClient> syncHub,
        IAppTemplateCatalog appTemplateCatalog,
        IAppRepositorySearchService appRepositorySearchService
    )
    {
        _giteaClient = giteaClient;
        _checkout = checkout;
        _repository = repository;
        _syncHub = syncHub;
        _appTemplateCatalog = appTemplateCatalog;
        _appRepositorySearchService = appRepositorySearchService;
    }

    /// <summary>
    /// Returns a list over repositories specified by search parameters
    /// </summary>
    /// <remarks>
    /// All parameters create the search parameters. With <paramref name="excludeNonAppRepos"/>, the shared
    /// repositories ({owner}-datamodels, {owner}-content and {owner}-resources) are left out of the page and the
    /// total count, and the page count stays Gitea's. It can't be combined with a keyword. Archived repositories are
    /// left out unless <paramref name="includeArchived"/> is set.
    /// </remarks>
    /// <returns>List of filtered repositories that user has access to.</returns>
    [AllowApiKey]
    [HttpGet]
    [Route("search")]
    public async Task<ActionResult<SearchResults?>> Search(
        [FromQuery] string? keyword,
        [FromQuery] int uId,
        [FromQuery] string? sortBy,
        [FromQuery] string? order,
        [FromQuery] int page,
        [FromQuery] int limit,
        [FromQuery] bool excludeNonAppRepos = false,
        [FromQuery] bool includeArchived = false
    )
    {
        if (excludeNonAppRepos && !string.IsNullOrEmpty(keyword))
        {
            return BadRequest("excludeNonAppRepos can't be combined with keyword.");
        }

        SearchOptions searchOptions = new SearchOptions
        {
            Keyword = keyword,
            UId = uId,
            SortBy = sortBy,
            Order = order,
            Page = page,
            Limit = limit,
            IncludeArchived = includeArchived,
        };
        return excludeNonAppRepos
            ? await _appRepositorySearchService.SearchApps(searchOptions)
            : await _giteaClient.SearchRepo(searchOptions);
    }

    /// <summary>
    /// Action used to copy an existing app under the current org.
    /// </summary>
    /// <remarks>
    /// A pull request is automatically created in the new repository,
    /// containing changes to ensure that the app is operational.
    /// </remarks>
    /// <returns>
    /// The newly created repository.
    /// </returns>
    [Authorize]
    [HttpPost]
    [Route("repo/{org}/copy-app")]
    public async Task<IActionResult> CopyApp(
        string org,
        [FromQuery] string? sourceRepository,
        [FromQuery] string? targetRepository,
        [FromQuery] string? targetOrg
    )
    {
        (bool isValid, IActionResult? errorResponse) = await IsValidCopyAppRequestAsync(
            org,
            sourceRepository,
            targetRepository,
            targetOrg
        );
        if (!isValid)
        {
            return errorResponse!;
        }

        targetOrg ??= org;

        string developer = AuthenticationHelper.GetDeveloperUserName(HttpContext);

        try
        {
            RepositoryModel repo = await _repository.CopyRepository(
                org,
                sourceRepository,
                targetRepository,
                developer,
                targetOrg
            );

            if (repo.RepositoryCreatedStatus == HttpStatusCode.Created)
            {
                return Created(repo.CloneUrl, repo);
            }

            await _repository.DeleteRepository(targetOrg, targetRepository);
            return StatusCode((int)repo.RepositoryCreatedStatus);
        }
        catch (Exception e)
        {
            await _repository.DeleteRepository(targetOrg, targetRepository);
            return StatusCode(500, e);
        }
    }

    private async Task<(bool IsValid, IActionResult? ErrorResponse)> IsValidCopyAppRequestAsync(
        string org,
        string? sourceRepository,
        string? targetRepository,
        string? targetOrg
    )
    {
        if (!string.IsNullOrWhiteSpace(targetOrg) && !Guard.IsValidOrganization(targetOrg))
        {
            return (false, BadRequest($"{targetOrg} is not a valid name for an organization."));
        }
        if (!IsNameForNewApp(targetOrg ?? org, targetRepository))
        {
            return (false, BadRequest($"{targetRepository} is an invalid repository name."));
        }

        // The source is an app that exists, so it may have a name a new app may not have.
        try
        {
            Guard.AssertValidAppRepoName(sourceRepository);
        }
        catch (ArgumentException)
        {
            return (false, BadRequest($"{sourceRepository} is an invalid repository name."));
        }

        string repoToCheck = targetOrg ?? org;

        var existingRepo = await _giteaClient.GetRepository(repoToCheck, targetRepository);

        if (existingRepo != null)
        {
            return (false, Conflict());
        }

        return (true, null);
    }

    // The owner may be a user, whose apps have no AppIdentifier, so the name and the kind are checked instead.
    private static bool IsNameForNewApp(string owner, string? repository) =>
        AppName.TryParse(repository, out AppName app)
        && RepositoryIdentifier.KindOf(owner, app.Value) == RepositoryKind.App;

    /// <summary>
    /// List all repos for an organization
    /// </summary>
    /// <returns>List of repos</returns>
    [HttpGet]
    [Route("org/{org}")]
    public Task<IList<RepositoryModel>> OrgRepos(string org)
    {
        return _giteaClient.GetOrgRepos(org);
    }

    /// <summary>
    /// Action used to create a new app
    /// </summary>
    /// <param name="request">Create app request object containing the necessary information to create the app.</param>
    /// <returns>
    /// An indication if app was created successful or not.
    /// </returns>
    [Authorize]
    [HttpPost]
    [Route("create-app")]
    public async Task<ActionResult<RepositoryModel>> CreateApp([FromBody] CreateAppRequest request)
    {
        if (!IsNameForNewApp(request.Org, request.Repository))
        {
            return BadRequest($"{request.Repository} is an invalid repository name.");
        }

        AppTemplate appTemplate;
        if (string.IsNullOrWhiteSpace(request.AppTemplate))
        {
            appTemplate = _appTemplateCatalog.GetDefaultAppTemplate();
        }
        else if (!_appTemplateCatalog.TryGetAppTemplate(request.AppTemplate, out AppTemplate? requestedAppTemplate))
        {
            return BadRequest(
                $"'{request.AppTemplate}' is not a known app template. Available: "
                    + $"{string.Join(", ", _appTemplateCatalog.GetAppTemplates().Select(template => template.Id))}."
            );
        }
        else
        {
            appTemplate = requestedAppTemplate;
        }

        try
        {
            var config = new ServiceConfiguration
            {
                RepositoryName = request.Repository,
                ServiceName = request.Repository,
            };

            var repositoryResult = await _repository.CreateService(
                request.Org,
                config,
                request.Template != null ? [request.Template] : [],
                appTemplate
            );

            if (repositoryResult.RepositoryCreatedStatus == HttpStatusCode.Created)
            {
                return Created(repositoryResult.CloneUrl, repositoryResult);
            }
            return StatusCode((int)repositoryResult.RepositoryCreatedStatus, repositoryResult);
        }
        catch (CustomTemplateException ex)
        {
            return BadRequest(new { error = nameof(CustomTemplateException), message = ex.Message });
        }
    }

    /// <summary>
    /// Returns a given app repository
    /// </summary>
    /// <param name="org">Unique identifier of the organization responsible for the app.</param>
    /// <param name="repository">The app repository</param>
    /// <returns>The given app repository</returns>
    [HttpGet]
    [Route("repo/{org}/{repository:regex(^(?!datamodels$)[[a-z]][[a-z0-9-]]{{1,28}}[[a-z0-9]]$)}/metadata")]
    public async Task<RepositoryModel> GetRepository(string org, string repository)
    {
        RepositoryModel returnRepository = await _giteaClient.GetRepository(org, repository);
        return returnRepository;
    }

    /// <summary>
    /// This method returns the status of a given repository
    /// </summary>
    /// <param name="org">Unique identifier of the organization responsible for the app.</param>
    /// <param name="repository">The repository</param>
    /// <returns>The repository status</returns>
    [HttpGet]
    [Route("repo/{org}/{repository:regex(^(?!datamodels$)[[a-z]][[a-z0-9-]]{{1,28}}[[a-z0-9]]$)}/status")]
    public async Task<RepoStatus> RepoStatus(string org, string repository) =>
        await _checkout.Status(await GetAuthenticatedContext(org, repository), HttpContext.RequestAborted);

    /// <summary>
    /// This method returns the git diff between the working directory and the current branch's HEAD commit for a given repository
    /// </summary>
    /// <param name="org">Unique identifier of the organization responsible for the app.</param>
    /// <param name="repository">The repository</param>
    /// <returns>A dictionary of modified or new files and the git diff</returns>
    [HttpGet]
    [Route("repo/{org}/{repository:regex(^(?!datamodels$)[[a-z]][[a-z0-9-]]{{1,28}}[[a-z0-9]]$)}/diff")]
    public async Task<Dictionary<string, string>> RepoDiff(string org, string repository) =>
        await _checkout.Diff(await GetAuthenticatedContext(org, repository), HttpContext.RequestAborted);

    /// <summary>
    /// Pull remote changes for a given repo
    /// </summary>
    /// <param name="org">Unique identifier of the organization responsible for the app.</param>
    /// <param name="repository">Name of the repository</param>
    /// <returns>Repo status</returns>
    [HttpGet]
    [Route("repo/{org}/{repository:regex(^(?!datamodels$)[[a-z]][[a-z0-9-]]{{1,28}}[[a-z0-9]]$)}/pull")]
    public async Task<RepoStatus> Pull(string org, string repository) =>
        await _checkout.Pull(await GetAuthenticatedContext(org, repository), HttpContext.RequestAborted);

    /// <summary>
    /// Replaces the local repository of the user with a new clone of the repo
    /// </summary>
    /// <param name="org">Unique identifier of the organization responsible for the app.</param>
    /// <param name="repository">the name of the local repository to reset</param>
    [HttpGet]
    [Route("repo/{org}/{repository:regex(^(?!datamodels$)[[a-z]][[a-z0-9-]]{{1,28}}[[a-z0-9]]$)}/reset")]
    public async Task<ActionResult> ResetLocalRepository(string org, string repository)
    {
        await _checkout.Reset(await GetAuthenticatedContext(org, repository), HttpContext.RequestAborted);
        return Ok();
    }

    /// <summary>
    /// Pushes changes for a given repo
    /// </summary>
    /// <param name="org">Unique identifier of the organization responsible for the app.</param>
    /// <param name="repository">the name of the local repository to reset</param>
    /// <param name="commitInfo">Info about the commit</param>
    [HttpPost]
    [Route("repo/{org}/{repository:regex(^(?!datamodels$)[[a-z]][[a-z0-9-]]{{1,28}}[[a-z0-9]]$)}/commit-and-push")]
    public async Task<ActionResult> CommitAndPushRepo(string org, string repository, [FromBody] CommitInfo commitInfo)
    {
        AltinnAuthenticatedRepoEditingContext repo = await GetAuthenticatedContext(org, repository);
        ShareResult result = await _checkout.Share(repo, commitInfo.Message, HttpContext.RequestAborted);
        switch (result)
        {
            case ShareResult.Conflict conflict:
                return GitConflict(
                    GitErrorCodes.NonFastForwardError,
                    $"Others have changed the same lines in: {string.Join(", ", conflict.Files)}"
                );
            case ShareResult.Rejected rejected:
                return GitConflict(GitErrorCodes.PushRefused, rejected.Reason);
            case ShareResult.Shared shared:
                await NotifyFileSyncSuccesses(repo.Developer, shared.IncomingFiles);
                return Ok();
            default:
                return Ok();
        }
    }

    private ConflictObjectResult GitConflict(string errorCode, string detail)
    {
        ProblemDetails problem = ProblemDetailsUtils.GenerateProblemDetails(errorCode, HttpStatusCode.Conflict);
        problem.Detail = detail;
        return Conflict(problem);
    }

    private async Task NotifyFileSyncSuccesses(string developer, IEnumerable<string> filePaths)
    {
        foreach (string filePath in filePaths)
        {
            Source source = new(Path.GetFileName(filePath), filePath);
            SyncSuccess syncSuccess = new(source);
            await _syncHub.Clients.Group(developer).FileSyncSuccess(syncSuccess);
        }
    }

    /// <summary>
    /// Returns information about a given branch
    /// </summary>
    /// <param name="org">Unique identifier of the organization responsible for the app.</param>
    /// <param name="repository">The name of repository</param>
    /// <param name="branch">Name of branch</param>
    /// <returns>The branch info, or no content if the branch does not exist in Gitea</returns>
    [HttpGet]
    [Route("repo/{org}/{repository:regex(^(?!datamodels$)[[a-z]][[a-z0-9-]]{{1,28}}[[a-z0-9]]$)}/branches/branch")]
    public async Task<Branch> Branch(string org, string repository, [FromQuery] string? branch) =>
        await _giteaClient.GetBranch(org, repository, branch);

    /// <summary>
    /// Returns a list of branches in the repository
    /// </summary>
    /// <param name="org">Unique identifier of the organization responsible for the app.</param>
    /// <param name="repository">The name of repository</param>
    /// <returns>List of branches</returns>
    [HttpGet]
    [Route("repo/{org}/{repository:regex(^(?!datamodels$)[[a-z]][[a-z0-9-]]{{1,28}}[[a-z0-9]]$)}/branches")]
    public async Task<ActionResult<List<Branch>>> Branches(string org, string repository)
    {
        try
        {
            List<Branch> branches = await _giteaClient.GetBranches(org, repository);
            if (branches == null || branches.Count == 0)
            {
                return NoContent();
            }
            return Ok(branches);
        }
        catch (Exception)
        {
            return StatusCode(StatusCodes.Status500InternalServerError);
        }
    }

    /// <summary>
    /// Creates a new branch in the repository
    /// </summary>
    /// <param name="org">Unique identifier of the organization responsible for the app.</param>
    /// <param name="repository">The name of repository</param>
    /// <param name="request">The branch creation request</param>
    /// <returns>The created branch</returns>
    [HttpPost]
    [Route("repo/{org}/{repository:regex(^(?!datamodels$)[[a-z]][[a-z0-9-]]{{1,28}}[[a-z0-9]]$)}/branches")]
    public async Task<ActionResult<Branch>> CreateBranch(
        string org,
        string repository,
        [FromBody] CreateBranchRequest request
    )
    {
        if (string.IsNullOrWhiteSpace(request?.BranchName))
        {
            return BadRequest("Branch name is required");
        }

        if (!IsValidBranchName(request.BranchName))
        {
            return BadRequest($"{request.BranchName} is an invalid branch name.");
        }

        return Ok(await _giteaClient.CreateBranch(org, repository, request.BranchName));
    }

    /// <summary>
    /// Deletes a branch from the repository
    /// </summary>
    /// <param name="org">Unique identifier of the organization responsible for the app.</param>
    /// <param name="repository">The name of repository</param>
    /// <param name="branchName">The name of the branch to delete</param>
    [HttpDelete]
    [Route(
        "repo/{org}/{repository:regex(^(?!datamodels$)[[a-z]][[a-z0-9-]]{{1,28}}[[a-z0-9]]$)}/branches/{**branchName}"
    )]
    public async Task<ActionResult> DeleteBranch(string org, string repository, [FromRoute] string branchName)
    {
        if (!IsValidBranchName(branchName))
        {
            return BadRequest($"{branchName} is an invalid branch name.");
        }

        AltinnAuthenticatedRepoEditingContext repo = await GetAuthenticatedContext(org, repository);
        DeleteBranchResult result = await _checkout.DeleteBranch(repo, branchName, HttpContext.RequestAborted);
        return result switch
        {
            DeleteBranchResult.DefaultBranchProtected => BadRequest("Cannot delete the default branch."),
            DeleteBranchResult.CheckedOutBranchProtected => BadRequest(
                "Cannot delete the currently checked out branch."
            ),
            _ => NoContent(),
        };
    }

    private static bool IsValidBranchName(string branchName)
    {
        try
        {
            Guard.AssertValidRepoBranchName(branchName);
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    /// <summary>
    /// Gets information about the current branch
    /// </summary>
    /// <param name="org">Unique identifier of the organization responsible for the app.</param>
    /// <param name="repository">The name of repository</param>
    /// <returns>Information about the current branch</returns>
    [HttpGet]
    [Route("repo/{org}/{repository:regex(^(?!datamodels$)[[a-z]][[a-z0-9-]]{{1,28}}[[a-z0-9]]$)}/current-branch")]
    public ActionResult<CurrentBranchInfo> GetCurrentBranch(string org, string repository) =>
        Ok(_checkout.CurrentBranch(GetEditingContext(org, repository)));

    /// <summary>
    /// Checks out a specific branch
    /// </summary>
    /// <param name="org">Unique identifier of the organization responsible for the app.</param>
    /// <param name="repository">The name of repository</param>
    /// <param name="request">The checkout request</param>
    /// <returns>The updated repository status</returns>
    [HttpPost]
    [Route("repo/{org}/{repository:regex(^(?!datamodels$)[[a-z]][[a-z0-9-]]{{1,28}}[[a-z0-9]]$)}/checkout")]
    public async Task<ActionResult<RepoStatus>> CheckoutBranch(
        string org,
        string repository,
        [FromBody] CheckoutBranchRequest request
    )
    {
        if (string.IsNullOrWhiteSpace(request?.BranchName))
        {
            return BadRequest("Branch name is required");
        }

        if (!IsValidBranchName(request.BranchName))
        {
            return BadRequest($"{request.BranchName} is an invalid branch name.");
        }

        SwitchResult result = await _checkout.SwitchBranch(
            await GetAuthenticatedContext(org, repository),
            request.BranchName,
            HttpContext.RequestAborted
        );
        return result switch
        {
            SwitchResult.UncommittedChanges blocked => Conflict(
                new UncommittedChangesError
                {
                    Error = "Cannot switch branches with uncommitted changes",
                    Message =
                        "You have uncommitted changes. Please commit and push your changes, or discard them before switching branches.",
                    UncommittedFiles = blocked
                        .Files.Select(file => new UncommittedFile
                        {
                            FilePath = file.FilePath,
                            Status = file.FileStatus.ToString(),
                        })
                        .ToList(),
                    CurrentBranch = blocked.CurrentBranch,
                    TargetBranch = request.BranchName,
                }
            ),
            SwitchResult.Switched switched => Ok(switched.Status),
            _ => throw new UnreachableException(),
        };
    }

    /// <summary>
    /// Discards all local changes in the repository
    /// </summary>
    /// <param name="org">Unique identifier of the organization responsible for the app.</param>
    /// <param name="repository">The name of repository</param>
    /// <returns>The updated repository status</returns>
    [HttpPost]
    [Route("repo/{org}/{repository:regex(^(?!datamodels$)[[a-z]][[a-z0-9-]]{{1,28}}[[a-z0-9]]$)}/discard-changes")]
    public async Task<ActionResult<RepoStatus>> DiscardLocalChanges(string org, string repository) =>
        Ok(await _checkout.DiscardChanges(GetEditingContext(org, repository), HttpContext.RequestAborted));

    /// <summary>
    /// Gets the repository content
    /// </summary>
    [HttpGet]
    [Route("repo/{org}/{repository:regex(^(?!datamodels$)[[a-z]][[a-z0-9-]]{{1,28}}[[a-z0-9]]$)}/contents")]
    public ActionResult Contents(string org, string repository, [FromQuery] string path = "")
    {
        List<FileSystemObject> contents = _repository.GetContents(org, repository, path);

        if (contents == null)
        {
            return BadRequest("User does not have a local clone of the repository.");
        }

        return Ok(contents);
    }

    /// <summary>
    /// Gets the repository content as a zip file
    /// the boolean parameter full, indicates if only files git considers changed should be included,
    /// or if the whole repo should be included
    /// </summary>
    [HttpGet]
    [Route("repo/{org}/{repository:regex(^(?!datamodels$)[[a-z]][[a-z0-9-]]{{1,28}}[[a-z0-9]]$)}/contents.zip")]
    public async Task<ActionResult> ContentsZip(string org, string repository, [FromQuery] bool full)
    {
        AltinnRepoContext appContext = AltinnRepoContext.FromOrgRepo(org, repository);
        string appRoot;
        try
        {
            appRoot = _repository.GetAppPath(appContext.Org, appContext.Repo);

            if (!Directory.Exists(appRoot))
            {
                return BadRequest("User does not have a local clone of the repository.");
            }
        }
        catch (ArgumentOutOfRangeException)
        {
            return BadRequest("User does not have a local clone of the repository.");
        }

        var zipType = full ? "full" : "changes";
        var zipFileName = $"{appContext.Org}-{appContext.Repo}-{zipType}.zip";
        var tempAltinnFolderPath = Path.Combine(Path.GetTempPath(), "altinn");
        Directory.CreateDirectory(tempAltinnFolderPath);
        var zipFilePath = Path.Combine(tempAltinnFolderPath, Path.GetRandomFileName());

        var fileStream = new FileStream(
            zipFilePath,
            FileMode.CreateNew,
            FileAccess.ReadWrite,
            FileShare.Read,
            512,
            FileOptions.DeleteOnClose
        );
        try
        {
            using var archive = new ZipArchive(fileStream, ZipArchiveMode.Create, leaveOpen: true);
            IEnumerable<string> changedFiles;
            if (full)
            {
                changedFiles = RepositoryFileAccess
                    .GetFiles(appRoot, appRoot, recursive: true)
                    .Select(file => Path.GetRelativePath(appRoot, file));
            }
            else
            {
                List<RepositoryContent> uncommittedFiles = await _checkout.ChangedFiles(
                    GetEditingContext(org, repository),
                    HttpContext.RequestAborted
                );
                changedFiles = uncommittedFiles
                    .Where(f => f.FileStatus != FileStatus.DeletedFromWorkdir)
                    .Select(f => f.FilePath);
            }

            foreach (var changedFile in changedFiles)
            {
                string filePath = RepositoryFileAccess.Validate(appRoot, Path.Join(appRoot, changedFile));
                archive.CreateEntryFromFile(filePath, changedFile);
            }
        }
        catch
        {
            fileStream.Dispose();
            throw;
        }

        fileStream.Seek(0, SeekOrigin.Begin);

        return File(fileStream, "application/zip", zipFileName);
    }

    private AltinnRepoEditingContext GetEditingContext(string org, string repository) =>
        AltinnRepoEditingContext.FromOrgRepoDeveloper(
            org,
            repository,
            AuthenticationHelper.GetDeveloperUserName(HttpContext)
        );

    private async Task<AltinnAuthenticatedRepoEditingContext> GetAuthenticatedContext(string org, string repository) =>
        AltinnAuthenticatedRepoEditingContext.FromEditingContext(
            GetEditingContext(org, repository),
            await HttpContext.GetDeveloperAppTokenAsync()
        );
}
