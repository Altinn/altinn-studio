using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using Altinn.Authorization.ABAC.Utils;
using Altinn.Authorization.ABAC.Xacml;
using Altinn.ResourceRegistry.Core.Models;
using Altinn.Studio.Designer.Clients.Interfaces;
using Altinn.Studio.Designer.Configuration;
using Altinn.Studio.Designer.Enums;
using Altinn.Studio.Designer.Helpers;
using Altinn.Studio.Designer.Infrastructure.GitRepository;
using Altinn.Studio.Designer.ModelBinding.Constants;
using Altinn.Studio.Designer.Models;
using Altinn.Studio.Designer.RepositoryClient.Model;
using Altinn.Studio.Designer.Services.Interfaces;
using Altinn.Studio.Designer.Services.Interfaces.Checkouts;
using Altinn.Studio.Designer.TypedHttpClients.ResourceRegistryOptions;
using Altinn.Studio.PolicyAdmin;
using Altinn.Studio.PolicyAdmin.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RepositoryModel = Altinn.Studio.Designer.RepositoryClient.Model.Repository;

namespace Altinn.Studio.Designer.Controllers;

[Authorize]
[AutoValidateAntiforgeryToken]
public class ResourceAdminController : ControllerBase
{
    private readonly IGiteaClient _giteaClient;
    private readonly IRepository _repository;
    private readonly IResourceRegistryOptions _resourceRegistryOptions;
    private readonly IMemoryCache _memoryCache;
    private readonly CacheSettings _cacheSettings;
    private readonly IOrgService _orgService;
    private readonly IResourceRegistry _resourceRegistry;
    private readonly IResourceEnvironmentsService _resourceEnvironmentsService;
    private readonly IFolderHistoryReader _folderHistoryReader;
    private readonly ILogger<ResourceAdminController> _logger;
    private readonly IRepoCheckout _checkout;

    /// <summary>
    /// Limits how many policies are fetched from the resource registry at the same time.
    /// </summary>
    private const int MaxConcurrentPolicyRequests = 10;

    public ResourceAdminController(
        IGiteaClient giteaClient,
        IRepository repository,
        IResourceRegistryOptions resourceRegistryOptions,
        IMemoryCache memoryCache,
        IOptions<CacheSettings> cacheSettings,
        IOrgService orgService,
        IResourceRegistry resourceRegistry,
        IResourceEnvironmentsService resourceEnvironmentsService,
        IEnvironmentsService environmentsService,
        IFolderHistoryReader folderHistoryReader,
        ILogger<ResourceAdminController> logger,
        IRepoCheckout checkout
    )
    {
        _giteaClient = giteaClient;
        _repository = repository;
        _resourceRegistryOptions = resourceRegistryOptions;
        _memoryCache = memoryCache;
        _cacheSettings = cacheSettings.Value;
        _orgService = orgService;
        _resourceRegistry = resourceRegistry;
        _resourceEnvironmentsService = resourceEnvironmentsService;
        _folderHistoryReader = folderHistoryReader;
        _logger = logger;
        _checkout = checkout;
    }

    [HttpPost]
    [Authorize(Policy = AltinnPolicy.MustHaveGiteaResourceAccessListPermission)]
    [Route("designer/api/{env}/{org}/resources/accesslist/")]
    public async Task<ActionResult<AccessList>> CreateAccessList(
        string env,
        string org,
        [FromBody] AccessList accessList
    )
    {
        return await _resourceRegistry.CreateAccessList(org, env, accessList);
    }

    [HttpGet]
    [Authorize(Policy = AltinnPolicy.MustHaveGiteaResourceAccessListPermission)]
    [Route("designer/api/{env}/{org}/resources/accesslist/")]
    public async Task<ActionResult<PagedAccessListResponse>> GetAccessLists(
        string env,
        string org,
        [FromQuery] string page
    )
    {
        return await _resourceRegistry.GetAccessLists(org, env, page);
    }

    [HttpGet]
    [Authorize(Policy = AltinnPolicy.MustHaveGiteaResourceAccessListPermission)]
    [Route("designer/api/{env}/{org}/resources/accesslist/{identifier}")]
    public async Task<ActionResult<AccessList>> GetAccessList(string env, string org, string identifier)
    {
        return await _resourceRegistry.GetAccessList(org, identifier, env);
    }

    [HttpGet]
    [Authorize(Policy = AltinnPolicy.MustHaveGiteaResourceAccessListPermission)]
    [Route("designer/api/{env}/{org}/resources/accesslist/{identifier}/members")]
    public async Task<ActionResult<PagedAccessListMembersResponse>> GetAccessListMembers(
        string env,
        string org,
        string identifier,
        [FromQuery] string page
    )
    {
        return await _resourceRegistry.GetAccessListMembers(org, identifier, env, page);
    }

    [HttpDelete]
    [Authorize(Policy = AltinnPolicy.MustHaveGiteaResourceAccessListPermission)]
    [Route("designer/api/{env}/{org}/resources/accesslist/{identifier}")]
    public async Task<ActionResult> DeleteAccessList(string env, string org, string identifier, string etag)
    {
        return await _resourceRegistry.DeleteAccessList(org, identifier, env, etag);
    }

    [HttpPut]
    [Authorize(Policy = AltinnPolicy.MustHaveGiteaResourceAccessListPermission)]
    [Route("designer/api/{env}/{org}/resources/accesslist/{identifier}")]
    public async Task<ActionResult<AccessList>> UpdateAccessList(
        string env,
        string org,
        string identifier,
        [FromBody] AccessList accessList
    )
    {
        return await _resourceRegistry.UpdateAccessList(org, identifier, env, accessList);
    }

    [HttpPost]
    [Authorize(Policy = AltinnPolicy.MustHaveGiteaResourceAccessListPermission)]
    [Route("designer/api/{env}/{org}/resources/accesslist/{identifier}/members/")]
    public async Task<ActionResult> AddAccessListMembers(
        string env,
        string org,
        string identifier,
        [FromBody] AccessListOrganizationNumbers members
    )
    {
        ActionResult result = await _resourceRegistry.AddAccessListMembers(org, identifier, members, env);
        return result;
    }

    [HttpDelete]
    [Authorize(Policy = AltinnPolicy.MustHaveGiteaResourceAccessListPermission)]
    [Route("designer/api/{env}/{org}/resources/accesslist/{identifier}/members/")]
    public async Task<ActionResult> RemoveAccessListMember(
        string env,
        string org,
        string identifier,
        [FromBody] AccessListOrganizationNumbers members
    )
    {
        ActionResult result = await _resourceRegistry.RemoveAccessListMembers(org, identifier, members, env);
        return result;
    }

    [HttpGet]
    [Authorize(Policy = AltinnPolicy.MustHaveGiteaResourceAccessListPermission)]
    [Route("designer/api/{env}/{org}/resources/{id}/accesslists/")]
    public async Task<ActionResult<PagedAccessListResponse>> GetResourceAccessLists(
        string env,
        string org,
        string id,
        [FromQuery] string page
    )
    {
        return await _resourceRegistry.GetResourceAccessLists(org, id, env, page);
    }

    [HttpPost]
    [Authorize(Policy = AltinnPolicy.MustHaveGiteaResourceAccessListPermission)]
    [Route("designer/api/{env}/{org}/resources/{id}/accesslists/{listId}")]
    public async Task<ActionResult<ResourceAccessList>> AddResourceAccessList(
        string env,
        string org,
        string id,
        string listId
    )
    {
        HttpStatusCode statusCode = await _resourceRegistry.AddResourceAccessList(org, id, listId, env);
        return new StatusCodeResult(((int)statusCode));
    }

    [HttpDelete]
    [Authorize(Policy = AltinnPolicy.MustHaveGiteaResourceAccessListPermission)]
    [Route("designer/api/{env}/{org}/resources/{id}/accesslists/{listId}")]
    public async Task<ActionResult> RemoveResourceAccessList(string env, string org, string id, string listId)
    {
        HttpStatusCode statusCode = await _resourceRegistry.RemoveResourceAccessList(org, id, listId, env);
        return new StatusCodeResult(((int)statusCode));
    }

    [HttpGet]
    [Route("designer/api/{org}/resources/allaccesslists")]
    public async Task<ActionResult> GetAllAccessLists(string org)
    {
        // check that the user is member of at least one Resources-Publish-XXXX team in the given organization to
        // call this service. We use the Resources-Publish team instead of the AccessLists team, so users
        // publishing resource can also set accesslists in policy (but might not have access to change acceslists)
        bool hasPublishResourcePermission = await HasPublishResourcePermissionInAnyEnv(org);
        if (!hasPublishResourcePermission)
        {
            return StatusCode(403);
        }

        IReadOnlyList<string> envs = _resourceEnvironmentsService.GetEnvironmentsForOrg(org);
        List<AccessList> allAccessLists = [];
        foreach (string environment in envs)
        {
            List<AccessList> envAccessLists = await GetAllAccessListsForEnv(environment, org);
            allAccessLists.AddRange(
                envAccessLists.Where(envAccessList =>
                {
                    bool isAlreadyInList = allAccessLists.Any(accessList =>
                        accessList.Identifier == envAccessList.Identifier
                    );
                    return !isAlreadyInList;
                })
            );
        }

        return Ok(allAccessLists);
    }

    private async Task<bool> HasPublishResourcePermissionInAnyEnv(string org)
    {
        List<Team> teams = await _giteaClient.GetTeams();
        IReadOnlyList<string> envs = _resourceEnvironmentsService.GetEnvironmentsForOrg(org);

        bool isTeamMember = teams.Any(team =>
            team.Organization.Username.Equals(org, StringComparison.OrdinalIgnoreCase)
            && envs.Any(env => team.Name.Equals($"Resources-Publish-{env}", StringComparison.OrdinalIgnoreCase))
        );
        return isTeamMember;
    }

    private async Task<List<AccessList>> GetAllAccessListsForEnv(string env, string org)
    {
        List<AccessList> accessLists = [];
        try
        {
            PagedAccessListResponse pagedListResponse = await _resourceRegistry.GetAccessLists(org, env, "");
            accessLists.AddRange(pagedListResponse.Data!);
            string? nextPage = pagedListResponse.NextPage;

            while (!string.IsNullOrWhiteSpace(nextPage))
            {
                PagedAccessListResponse nextPagedListResponse = await _resourceRegistry.GetAccessLists(
                    org,
                    env,
                    nextPage
                );
                accessLists.AddRange(nextPagedListResponse.Data!);
                nextPage = nextPagedListResponse.NextPage;
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Error fetching access lists for org {org} in env {env}: {ex.Message}");
        }

        return accessLists;
    }

    [HttpGet]
    [Route("designer/api/{org}/resources")]
    public async Task<ActionResult<RepositoryModel>> GetRepository(string org)
    {
        IList<RepositoryModel> repositories = await _giteaClient.GetOrgRepos(org);

        foreach (RepositoryModel repo in repositories)
        {
            if (repo.FullName.ToLower().Contains("resources"))
            {
                return repo;
            }
        }

        return StatusCode(204);
    }

    /// <summary>
    /// Gets the environments the organization can publish resources to, in the order they should
    /// be presented to the user.
    /// </summary>
    /// <param name="org">The short name of the organization</param>
    /// <returns>The environment names, for example tt02 and prod</returns>
    [HttpGet]
    [Route("designer/api/{org}/resources/environments")]
    public ActionResult<IReadOnlyList<string>> GetResourceEnvironments(string org)
    {
        return Ok(_resourceEnvironmentsService.GetEnvironmentsForOrg(org));
    }

    /*
    * The Altinn 2 roles below are deprecated and will be removed on 01.01.27. This list is kept in sync
    * with deprecatedAltinn2Roles in frontend/packages/shared/src/utils/altinn2RoleUtils.ts.
    */
    private static readonly List<string> s_deprecatedAltinn2Subjects =
    [
        "urn:altinn:rolecode:a0238",
        "urn:altinn:rolecode:a0236",
        "urn:altinn:rolecode:kladm",
        "urn:altinn:rolecode:a0293",
        "urn:altinn:rolecode:hvask",
        "urn:altinn:rolecode:a0294",
        "urn:altinn:rolecode:utinn",
        "urn:altinn:rolecode:gkbht",
        "urn:altinn:rolecode:loper",
        "urn:altinn:rolecode:boadm",
        "urn:altinn:rolecode:apiadmnuf",
        "urn:altinn:rolecode:pasig",
        "urn:altinn:rolecode:ektj",
        "urn:altinn:rolecode:siskd",
        "urn:altinn:rolecode:sens01",
        "urn:altinn:rolecode:revai",
        "urn:altinn:rolecode:pavad",
        "urn:altinn:rolecode:admai",
        "urn:altinn:rolecode:uiluf",
        "urn:altinn:rolecode:sens",
        "urn:altinn:rolecode:bobes",
        "urn:altinn:rolecode:a0288",
        "urn:altinn:rolecode:attst",
        "urn:altinn:rolecode:regna",
        "urn:altinn:rolecode:a0278",
        "urn:altinn:rolecode:priut",
        "urn:altinn:rolecode:a0241",
        "urn:altinn:rolecode:bobel",
        "urn:altinn:rolecode:a0286",
        "urn:altinn:rolecode:a0240",
        "urn:altinn:rolecode:utomr",
        "urn:altinn:rolecode:uihtl",
        "urn:altinn:rolecode:komab",
        "urn:altinn:rolecode:a0237",
        "urn:altinn:rolecode:a0212",
        "urn:altinn:rolecode:a0298",
        "urn:altinn:rolecode:hadm",
        "urn:altinn:rolecode:a0287",
        "urn:altinn:rolecode:eckeyrole",
        "urn:altinn:rolecode:apiadm",
        "urn:altinn:rolecode:signe",
        "urn:altinn:rolecode:a0239",
        "urn:altinn:rolecode:a0282",
    ];

    /// <summary>
    /// Lists the resources and apps owned by the organization whose policy still grants access to at
    /// least one deprecated Altinn 2 role, together with the policy itself.
    /// </summary>
    [HttpGet]
    [Route("designer/api/{org}/resources/altinn2resourcepolicies/{env}")]
    public async Task<ActionResult<List<ResourceWithAltinn2Subject>>> GetAltinn2ResourcePolicies(
        string org,
        string env,
        CancellationToken cancellationToken = default
    )
    {
        List<ServiceResource> environmentResources = await _resourceRegistry.GetServiceResourceList(
            env,
            includeApps: true,
            includeMigratedApps: true
        );

        List<SubjectResources> subjectResources = await _resourceRegistry.GetSubjectResources(
            s_deprecatedAltinn2Subjects,
            env
        );

        HashSet<string> resourcesWithAltinn2Subjects = subjectResources
            .SelectMany(subjectResource => subjectResource.Resources)
            .Select(resource => resource.Value)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        List<ServiceResource> resourcesToLoadPolicyFor = environmentResources
            .Where(resource =>
                resource?.Identifier is not null
                && string.Equals(resource.HasCompetentAuthority?.Orgcode, org, StringComparison.OrdinalIgnoreCase)
                && resourcesWithAltinn2Subjects.Contains(resource.Identifier)
            )
            .ToList();

        ConcurrentBag<ResourceWithAltinn2Subject> altinn2ResourcePolicies = [];
        List<FileSystemObject> resourceFiles = _repository.GetContents(org, RepositoryNames.Resources(org));

        await Parallel.ForEachAsync(
            resourcesToLoadPolicyFor,
            new ParallelOptions
            {
                MaxDegreeOfParallelism = MaxConcurrentPolicyRequests,
                CancellationToken = cancellationToken,
            },
            async (resource, _) =>
            {
                try
                {
                    XacmlPolicy policy = await _resourceRegistry.GetResourcePolicy(resource.Identifier, env);

                    if (policy != null)
                    {
                        altinn2ResourcePolicies.Add(
                            new ResourceWithAltinn2Subject()
                            {
                                Identifier = resource.Identifier,
                                ResourceType = resource.ResourceType,
                                Policy = PolicyConverter.ConvertPolicy(policy),
                                ExistsInGitea = resourceFiles.Exists(filename =>
                                    filename.Name.Equals(resource.Identifier)
                                ),
                            }
                        );
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(
                        ex,
                        "Could not fetch policy for resource {Identifier} in environment {Environment}",
                        SanitizeForLog(resource.Identifier),
                        SanitizeForLog(env)
                    );
                }
            }
        );

        return altinn2ResourcePolicies.OrderBy(resource => resource.Identifier, StringComparer.Ordinal).ToList();
    }

    private static string SanitizeForLog(string? value)
    {
        return value?.Replace("\r", string.Empty).Replace("\n", string.Empty) ?? string.Empty;
    }

    [HttpGet]
    [Route("designer/api/{org}/resources/resourcelist")]
    public async Task<ActionResult<List<ListviewServiceResource>>> GetRepositoryResourceList(
        string org,
        [FromQuery] bool includeEnvResources = false,
        [FromQuery] bool skipGiteaFields = false,
        [FromQuery] bool skipParseJson = false,
        CancellationToken cancellationToken = default
    )
    {
        string repository = RepositoryNames.Resources(org);
        IEnumerable<ListviewServiceResource> resources;
        List<ServiceResource> repositoryResourceList;
        List<ListviewServiceResource> listviewServiceResources = new List<ListviewServiceResource>();

        if (skipParseJson)
        {
            List<FileSystemObject> resourceFiles = _repository.GetContents(org, repository);
            repositoryResourceList = resourceFiles
                .Where(file => file.Type.Equals("Dir") && !file.Name.StartsWith("."))
                .Select(file =>
                {
                    return new ServiceResource { Identifier = file.Name, Title = new Dictionary<string, string>() };
                })
                .ToList();
        }
        else
        {
            repositoryResourceList = await _repository.GetServiceResources(org, repository, "", cancellationToken);
        }

        if (skipGiteaFields)
        {
            resources = repositoryResourceList.Select(resource => new ListviewServiceResource
            {
                Identifier = resource.Identifier,
                Title = resource.Title,
                Status = resource.Status,
            });
        }
        else
        {
            resources = await MapToListviewResourcesWithHistory(
                org,
                repository,
                repositoryResourceList,
                cancellationToken
            );
        }

        foreach (ListviewServiceResource listviewResource in resources)
        {
            listviewResource.HasPolicy = true;
            listviewResource.Environments = ["gitea"];
            listviewServiceResources.Add(listviewResource);
        }

        if (includeEnvResources)
        {
            IEnumerable<string> environments = _resourceEnvironmentsService.GetEnvironmentsForOrg(org);
            foreach (string environment in environments)
            {
                string cacheKey = $"resourcelist_${environment}";
                if (!_memoryCache.TryGetValue(cacheKey, out List<ServiceResource>? environmentResources))
                {
                    try
                    {
                        environmentResources = await _resourceRegistry.GetServiceResourceList(
                            environment,
                            includeApps: true,
                            includeMigratedApps: true
                        );

                        // This might look a bit weird (why not just set includeApps: false above?), but with includeApps: false, MigratedApp resources will not be returned either even with includeMigratedApps: true
                        environmentResources = environmentResources
                            .Where(resource => resource.ResourceType != ResourceType.AltinnApp)
                            .ToList();

                        var cacheEntryOptions = new MemoryCacheEntryOptions()
                            .SetPriority(CacheItemPriority.High)
                            .SetAbsoluteExpiration(TimeSpan.FromSeconds(_cacheSettings.DataNorgeApiCacheTimeout));
                        _memoryCache.Set(cacheKey, environmentResources, cacheEntryOptions);
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"Error fetching resource list for env {environment}: {ex.Message}");
                        environmentResources = [];
                    }
                }

                IEnumerable<ServiceResource> environmentResourcesForOrg = environmentResources!.Where(x =>
                    x.HasCompetentAuthority?.Orgcode != null
                    && x.HasCompetentAuthority.Orgcode.Equals(org, StringComparison.OrdinalIgnoreCase)
                );

                foreach (ServiceResource resource in environmentResourcesForOrg)
                {
                    ListviewServiceResource? listResource = listviewServiceResources.FirstOrDefault(x =>
                        x.Identifier == resource.Identifier
                    );
                    if (listResource == null)
                    {
                        listResource = new ListviewServiceResource
                        {
                            Identifier = resource.Identifier,
                            Title = resource.Title,
                            CreatedBy = "",
                            LastChanged = null,
                            Environments = [],
                            Status = resource.Status,
                        };
                        listviewServiceResources.Add(listResource);
                    }
                    else if (string.IsNullOrEmpty(listResource.Status))
                    {
                        listResource.Status = resource.Status;
                    }
                    listResource.Environments!.Add(environment);
                }
            }
        }

        // filter out MigratedApp resources which exist only on tt02
        return listviewServiceResources
            .Where(x =>
                x.Environments is not ["tt02"]
                || x.Identifier is null
                || !x.Identifier.StartsWith($"app_{org}_a", StringComparison.Ordinal)
            )
            .ToList();
    }

    private async Task<List<ListviewServiceResource>> MapToListviewResourcesWithHistory(
        string org,
        string repository,
        List<ServiceResource> serviceResources,
        CancellationToken cancellationToken
    )
    {
        AltinnRepoEditingContext editingContext = AltinnRepoEditingContext.FromOrgRepoDeveloper(
            org,
            repository,
            AuthenticationHelper.GetDeveloperUserName(HttpContext)
        );
        Dictionary<string, FolderHistory> historyByFolder = _folderHistoryReader.ReadTopLevelFolders(
            editingContext,
            cancellationToken
        );

        List<(ServiceResource Resource, FolderHistory? History)> resourcesWithHistory = serviceResources
            .Select(resource =>
                (
                    resource,
                    historyByFolder.GetValueOrDefault(
                        ResourceAdminHelper.GetResourceFileStructureName(resource.Identifier)
                    )
                )
            )
            .ToList();

        string[] authorNames = resourcesWithHistory
            .Where(resourceWithHistory => resourceWithHistory.History is not null)
            .Select(resourceWithHistory => resourceWithHistory.History!.FirstCommitAuthorName)
            .Distinct()
            .ToArray();
        string[] authorFullNames = await Task.WhenAll(authorNames.Select(_giteaClient.GetUserFullName));
        Dictionary<string, string> fullNameByAuthorName = authorNames
            .Zip(authorFullNames)
            .ToDictionary(names => names.First, names => names.Second);

        return resourcesWithHistory
            .Select(resourceWithHistory => new ListviewServiceResource
            {
                Identifier = resourceWithHistory.Resource.Identifier,
                Title = resourceWithHistory.Resource.Title,
                Status = resourceWithHistory.Resource.Status,
                CreatedBy = resourceWithHistory.History is null
                    ? null
                    : fullNameByAuthorName[resourceWithHistory.History.FirstCommitAuthorName],
                LastChanged = resourceWithHistory.History?.LastCommitTime.UtcDateTime,
            })
            .ToList();
    }

    [HttpGet]
    [Route("designer/api/{org}/resources/{repository}/{id}")]
    public async Task<ActionResult<ServiceResource>> GetResourceById(
        string org,
        string repository,
        string id,
        CancellationToken cancellationToken
    )
    {
        ServiceResource resource = await _repository.GetServiceResourceById(org, repository, id, cancellationToken);
        return resource != null ? resource : StatusCode(404);
    }

    [HttpGet]
    [Route("designer/api/{org}/resources/publishstatus/{repository}/{id}")]
    public async Task<ActionResult<ServiceResourceStatus>> GetPublishStatusById(
        string org,
        string repository,
        string id,
        CancellationToken cancellationToken
    )
    {
        ServiceResourceStatus resourceStatus = new() { PublishedVersions = [] };

        IEnumerable<string> environments = _resourceEnvironmentsService.GetEnvironmentsForOrg(org);
        foreach (string envir in environments)
        {
            resourceStatus.PublishedVersions.Add(await AddEnvironmentResourceStatus(envir, id));
        }

        return resourceStatus;
    }

    [Route("designer/api/{org}/resources/validate/{repository}/{id}")]
    public async Task<ActionResult> GetValidateResource(string org, string repository, string id)
    {
        ServiceResource resourceToValidate = await _repository.GetServiceResourceById(org, repository, id);
        if (resourceToValidate != null)
        {
            ValidationProblemDetails validationProblemDetails = ValidateResource(resourceToValidate);
            if (validationProblemDetails.Errors.Count == 0)
            {
                validationProblemDetails.Status = 200;
                validationProblemDetails.Title = "No validation errors occurred.";
            }

            return Ok(validationProblemDetails);
        }
        else
        {
            return StatusCode(400);
        }
    }

    [HttpPut]
    [Route("designer/api/{org}/resources/updateresource/{id}")]
    public async Task<ActionResult> UpdateResource(
        string org,
        string id,
        [FromBody] ServiceResource resource,
        CancellationToken cancellationToken = default
    )
    {
        resource.HasCompetentAuthority = await GetCompetentAuthorityFromOrg(org);
        await using IRepoEdit<IResourceFiles> edit = await Edit(org, cancellationToken);
        return await _repository.UpdateServiceResource(edit.Files, id, resource);
    }

    [HttpPost]
    [Route("designer/api/{org}/resources/addexistingresource/{resourceId}/{env}")]
    public async Task<ActionResult> AddExistingResource(
        string org,
        string resourceId,
        string env,
        CancellationToken cancellationToken = default
    )
    {
        string repository = RepositoryNames.Resources(org);
        List<ServiceResource> allResources = await _resourceRegistry.GetServiceResourceList(
            env.ToLower(),
            includeApps: true,
            includeMigratedApps: true
        );
        ServiceResource? resource = allResources.Find(r => r.Identifier == resourceId);
        if (resource == null)
        {
            return new StatusCodeResult(404);
        }
        resource.HasCompetentAuthority = await GetCompetentAuthorityFromOrg(org);
        XacmlPolicy policy = await _resourceRegistry.GetResourcePolicy(resourceId, env);
        await using IRepoEdit<IResourceFiles> edit = await Edit(org, cancellationToken);
        StatusCodeResult statusCodeResult = await _repository.AddServiceResource(edit.Files, resource);
        if (statusCodeResult.StatusCode != (int)HttpStatusCode.Created)
        {
            return statusCodeResult;
        }

        string resourceFileStructureName = ResourceAdminHelper.GetResourceFileStructureName(resourceId);
        await _repository.SavePolicy(edit.Files, resourceFileStructureName, policy);
        return Ok(resource);
    }

    [HttpPost]
    [Route("designer/api/{org}/resources/addresource")]
    public async Task<StatusCodeResult> AddResource(
        string org,
        [FromBody] ServiceResource resource,
        CancellationToken cancellationToken = default
    )
    {
        resource.HasCompetentAuthority = await GetCompetentAuthorityFromOrg(org);
        await using IRepoEdit<IResourceFiles> edit = await Edit(org, cancellationToken);
        return await _repository.AddServiceResource(edit.Files, resource);
    }

    [HttpGet]
    [Route("designer/api/{org}/resources/sectors")]
    public async Task<ActionResult<List<DataTheme>>> GetSectors(CancellationToken cancellationToken)
    {
        string cacheKey = "sectors";
        if (!_memoryCache.TryGetValue(cacheKey, out List<DataTheme>? sectors))
        {
            DataThemesContainer dataThemesContainer = await _resourceRegistryOptions.GetSectors(cancellationToken);

            var cacheEntryOptions = new MemoryCacheEntryOptions()
                .SetPriority(CacheItemPriority.High)
                .SetAbsoluteExpiration(TimeSpan.FromSeconds(_cacheSettings.DataNorgeApiCacheTimeout));

            sectors = dataThemesContainer.DataThemes;

            _memoryCache.Set(cacheKey, sectors, cacheEntryOptions);
        }

        return sectors!;
    }

    [HttpGet]
    [Route("designer/api/{org}/resources/losterms")]
    public async Task<ActionResult<List<LosTerm>>> GetGetLosTerms(CancellationToken cancellationToken)
    {
        string cacheKey = "losterms";
        if (!_memoryCache.TryGetValue(cacheKey, out List<LosTerm>? sectors))
        {
            LosTerms losTerms = await _resourceRegistryOptions.GetLosTerms(cancellationToken);

            var cacheEntryOptions = new MemoryCacheEntryOptions()
                .SetPriority(CacheItemPriority.High)
                .SetAbsoluteExpiration(TimeSpan.FromSeconds(_cacheSettings.DataNorgeApiCacheTimeout));

            sectors = losTerms.LosNodes;

            _memoryCache.Set(cacheKey, sectors, cacheEntryOptions);
        }

        return sectors!;
    }

    [HttpGet]
    [Route("designer/api/{org}/resources/eurovoc")]
    public async Task<ActionResult<List<EuroVocTerm>>> GetEuroVoc(CancellationToken cancellationToken)
    {
        string cacheKey = "eurovocs";
        if (!_memoryCache.TryGetValue(cacheKey, out List<EuroVocTerm>? sectors))
        {
            EuroVocTerms euroVocTerms = await _resourceRegistryOptions.GetEuroVocTerms(cancellationToken);

            var cacheEntryOptions = new MemoryCacheEntryOptions()
                .SetPriority(CacheItemPriority.High)
                .SetAbsoluteExpiration(TimeSpan.FromSeconds(_cacheSettings.DataNorgeApiCacheTimeout));

            sectors = euroVocTerms.EuroVocs;
            _memoryCache.Set(cacheKey, sectors, cacheEntryOptions);
        }

        return sectors!;
    }

    [HttpGet]
    [Route("designer/api/accesspackageservices/{accesspackage}/{env}")]
    public async Task<ActionResult<List<AccessPackageService>>> GetServicesForAccessPackage(
        string org,
        string accesspackage,
        string env
    )
    {
        // POST to get all resources per access package
        List<SubjectResources> subjectResources = await _resourceRegistry.GetSubjectResources([accesspackage], env);

        // GET full list of resources (with apps) in environment
        string cacheKey = $"resourcelist_with_apps${env}";
        if (!_memoryCache.TryGetValue(cacheKey, out List<ServiceResource>? environmentResources))
        {
            environmentResources = await _resourceRegistry.GetServiceResourceList(
                env,
                includeApps: true,
                includeMigratedApps: true
            );

            MemoryCacheEntryOptions cacheEntryOptions = new MemoryCacheEntryOptions()
                .SetPriority(CacheItemPriority.High)
                .SetAbsoluteExpiration(TimeSpan.FromSeconds(_cacheSettings.DataNorgeApiCacheTimeout));
            _memoryCache.Set(cacheKey, environmentResources, cacheEntryOptions);
        }

        List<AttributeMatchV2>? resources = subjectResources.Find(x => x.Subject.Urn == accesspackage)?.Resources;

        OrgList orgList = await GetOrgList();
        List<AccessPackageService> result = [];

        // return resources for all subjectResources
        resources?.ForEach(resourceMatch =>
        {
            ServiceResource? fullResource = environmentResources!.Find(x => x.Identifier == resourceMatch.Value);

            if (fullResource != null)
            {
                orgList.Orgs.TryGetValue(fullResource.HasCompetentAuthority!.Orgcode.ToLower(), out Org? organization);

                result.Add(
                    new AccessPackageService()
                    {
                        Identifier = resourceMatch.Value,
                        Title = fullResource.Title,
                        HasCompetentAuthority = fullResource.HasCompetentAuthority,
                        LogoUrl = organization!.Logo,
                    }
                );
            }
        });

        return result
            .OrderBy(x => x.Title?["nb"] == null)
            .ThenBy(x => x.Title?["nb"], StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    private ValidationProblemDetails ValidateResource(ServiceResource resource)
    {
        if (!ResourceAdminHelper.ValidDictionaryAttribute(resource.Title))
        {
            ModelState.AddModelError($"{resource.Identifier}.title", "resourceerror.missingtitle");
        }

        if (!ResourceAdminHelper.ValidDictionaryAttribute(resource.Description))
        {
            ModelState.AddModelError($"{resource.Identifier}.description", "resourceerror.missingdescription");
        }

        if (resource.ResourceType == null)
        {
            ModelState.AddModelError($"{resource.Identifier}.resourcetype", "resourceerror.missingresourcetype");
        }

        if (
            resource.Delegable.HasValue
            && resource.Delegable.Value
            && !ResourceAdminHelper.ValidDictionaryAttribute(resource.RightDescription)
        )
        {
            ModelState.AddModelError(
                $"{resource.Identifier}.rightDescription",
                "resourceerror.missingrightdescription"
            );
        }

        if (
            resource.ResourceType != ResourceType.MaskinportenSchema
            && (resource.AvailableForType == null || resource.AvailableForType.Count == 0)
        )
        {
            ModelState.AddModelError(
                $"{resource.Identifier}.availableForType",
                "resourceerror.missingavailablefortype"
            );
        }

        if (resource.ResourceType == ResourceType.MaskinportenSchema)
        {
            if (
                resource.ResourceReferences == null
                || !resource.ResourceReferences.Any((x) => x.ReferenceType == ResourceReferenceType.MaskinportenScope)
            )
            {
                ModelState.AddModelError(
                    $"{resource.Identifier}.resourceReferences",
                    "resourceerror.missingmaskinportenscope"
                );
            }
            for (int i = 0; i < resource.ResourceReferences?.Count; i++)
            {
                bool referenceError = string.IsNullOrEmpty(resource.ResourceReferences[i].Reference);
                bool referenceSourceError = resource.ResourceReferences[i].ReferenceSource == null;
                bool referenceTypeError = resource.ResourceReferences[i].ReferenceType == null;

                if (referenceError || referenceSourceError || referenceTypeError)
                {
                    ModelState.AddModelError(
                        $"{resource.Identifier}.resourceReferences[{i}]",
                        "resourceerror.missingresourcereferences."
                    );
                }
            }
        }

        if (resource.ResourceType == ResourceType.Consent)
        {
            if (string.IsNullOrWhiteSpace(resource.ConsentTemplate))
            {
                ModelState.AddModelError(
                    $"{resource.Identifier}.consentTemplate",
                    "resourceerror.missingconsenttemplate"
                );
            }
            if (!ResourceAdminHelper.ValidDictionaryAttribute(resource.ConsentText))
            {
                ModelState.AddModelError($"{resource.Identifier}.consentText", "resourceerror.missingconsenttext");
            }
        }

        if (resource.Status == null)
        {
            ModelState.AddModelError($"{resource.Identifier}.status", "resourceerror.missingstatus");
        }

        if (resource.ContactPoints == null || resource.ContactPoints.Count == 0)
        {
            ModelState.AddModelError($"{resource.Identifier}.contactPoints", "resourceerror.missingcontactpoints");
        }
        else
        {
            for (int i = 0; i < resource.ContactPoints.Count; i++)
            {
                var categoryError = string.IsNullOrWhiteSpace(resource.ContactPoints[i].Category);
                var emailError = string.IsNullOrWhiteSpace(resource.ContactPoints[i].Email);
                var telephoneError = string.IsNullOrWhiteSpace(resource.ContactPoints[i].Telephone);
                var contactPageError = string.IsNullOrWhiteSpace(resource.ContactPoints[i].ContactPage);

                if (categoryError && emailError && telephoneError && contactPageError)
                {
                    ModelState.AddModelError(
                        $"{resource.Identifier}.contactPoints[{i}]",
                        "resourceerror.missingcontactpoints."
                    );
                }
            }
        }

        ValidationProblemDetails details = ProblemDetailsFactory.CreateValidationProblemDetails(
            HttpContext,
            ModelState
        );

        return details;
    }

    [HttpPost]
    [Authorize(Policy = AltinnPolicy.MustHaveGiteaPublishResourcePermission)]
    [Route("designer/api/{org}/resources/publish/{repository}/{id}/{env}")]
    public async Task<ActionResult> PublishResource(string org, string repository, string id, string env)
    {
        if (repository == RepositoryNames.Resources(org))
        {
            string resourceFileStructureName = ResourceAdminHelper.GetResourceFileStructureName(id);
            string xacmlPolicyPath = _repository.GetPolicyPath(org, repository, resourceFileStructureName);
            ActionResult publishResult = await _repository.PublishResource(org, repository, id, env, xacmlPolicyPath);
            _memoryCache.Remove($"resourcelist_${env}");
            return publishResult;
        }
        else
        {
            Console.WriteLine("Invalid repository for resource");
            return new StatusCodeResult(400);
        }
    }

    /*
    * This endpoint is only used for publishing updated policies with Altinn 2 subjects. Policy files
    * are usually published together with resource metadata. When the Altinn 2 roles are deprecated on
    * 01.01.27, this endpoint can be removed
    */
    [HttpPost]
    [Authorize(Policy = AltinnPolicy.MustHaveGiteaPublishResourcePermission)]
    [ValidateAntiForgeryToken]
    [Route("designer/api/{org}/resources/publish/{repository}/{id}/{env}/policy")]
    public async Task<ActionResult> PublishResourcePolicy(
        string org,
        string repository,
        string id,
        string env,
        [FromBody] ResourcePolicy policyData
    )
    {
        // check if resource exists
        List<ServiceResource> allResources = await _resourceRegistry.GetServiceResourceList(
            env.ToLower(),
            includeApps: true,
            includeMigratedApps: true
        );
        ServiceResource? resource = allResources.Find(r => r.Identifier == id);
        if (resource == null)
        {
            return new StatusCodeResult(404);
        }
        // check if resource owner is correct
        else if (
            !string.Equals(resource.HasCompetentAuthority?.Orgcode, org, StringComparison.CurrentCultureIgnoreCase)
        )
        {
            return new StatusCodeResult(403);
        }

        if (repository == RepositoryNames.Resources(org))
        {
            XacmlPolicy xacmlPolicy = PolicyConverter.ConvertPolicy(policyData);

            byte[] policyContent;
            await using (MemoryStream stream = new MemoryStream())
            await using (XmlWriter xw = XmlWriter.Create(stream, new XmlWriterSettings { Indent = true, Async = true }))
            {
                XacmlSerializer.WritePolicy(xw, xacmlPolicy);
                xw.Flush();
                stream.Position = 0;
                policyContent = stream.ToArray();
            }

            ActionResult publishResult = await _resourceRegistry.PublishResourcePolicy(id, env, policyContent);
            return publishResult;
        }
        else
        {
            Console.WriteLine("Invalid repository for resource");
            return new StatusCodeResult(400);
        }
    }

    [HttpGet]
    [Route("designer/api/{org}/resources/consenttemplates")]
    public async Task<List<ConsentTemplate>> GetConsentTemplates(string org)
    {
        string cacheKey = $"consentTemplates${org}";
        if (!_memoryCache.TryGetValue(cacheKey, out List<ConsentTemplate>? consentTemplates))
        {
            consentTemplates = await _resourceRegistry.GetConsentTemplates(org);

            var cacheEntryOptions = new MemoryCacheEntryOptions()
                .SetPriority(CacheItemPriority.High)
                .SetAbsoluteExpiration(TimeSpan.FromSeconds(_cacheSettings.DataNorgeApiCacheTimeout));

            _memoryCache.Set(cacheKey, consentTemplates, cacheEntryOptions);
        }

        return consentTemplates!;
    }

    private async Task<CompetentAuthority?> GetCompetentAuthorityFromOrg(string org)
    {
        Org? organization = await GetOrg(org);
        if (organization == null)
        {
            return null;
        }
        return new CompetentAuthority()
        {
            Name = organization.Name,
            Organization = organization.Orgnr,
            Orgcode = org,
        };
    }

    private async Task<Org?> GetOrg(string org)
    {
        OrgList orgList = await GetOrgList();

        if (orgList.Orgs.TryGetValue(org, out Org? organization))
        {
            return organization;
        }

        return null;
    }

    private async Task<OrgList> GetOrgList()
    {
        string cacheKey = "orglist";
        if (!_memoryCache.TryGetValue(cacheKey, out OrgList? orgList))
        {
            orgList = await _orgService.GetOrgList();

            var cacheEntryOptions = new MemoryCacheEntryOptions()
                .SetPriority(CacheItemPriority.High)
                .SetAbsoluteExpiration(TimeSpan.FromSeconds(_cacheSettings.OrgListCacheTimeout));

            _memoryCache.Set(cacheKey, orgList, cacheEntryOptions);
        }

        return orgList!;
    }

    private async Task<ResourceVersionInfo> AddEnvironmentResourceStatus(string env, string id)
    {
        ServiceResource resource = await _resourceRegistry.GetResource(id, env);
        string? version;
        if (resource == null)
        {
            version = null;
        }
        else if (string.IsNullOrEmpty(resource.Version))
        {
            version = "N/A";
        }
        else
        {
            version = resource.Version;
        }
        return new ResourceVersionInfo() { Environment = env, Version = version };
    }

    private Task<IRepoEdit<IResourceFiles>> Edit(string org, CancellationToken cancellationToken) =>
        _checkout.Edit<IResourceFiles>(
            AltinnRepoEditingContext.FromOrgRepoDeveloper(
                org,
                RepositoryNames.Resources(org),
                AuthenticationHelper.GetDeveloperUserName(HttpContext)
            ),
            cancellationToken
        );
}
