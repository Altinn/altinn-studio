#nullable disable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Platform.Storage.Interface.Enums;
using Altinn.Platform.Storage.Interface.Models;
using Altinn.Studio.Designer.Clients.Interfaces;
using Altinn.Studio.Designer.Configuration;
using Altinn.Studio.Designer.Helpers;
using Altinn.Studio.Designer.Helpers.Extensions;
using Altinn.Studio.Designer.Infrastructure.GitRepository;
using Altinn.Studio.Designer.Models;
using Altinn.Studio.Designer.Models.App;
using Altinn.Studio.Designer.Services.Interfaces;
using Altinn.Studio.Designer.TypedHttpClients.AltinnStorage;
using Altinn.Studio.Designer.TypedHttpClients.Exceptions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Rest.TransientFaultHandling;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Altinn.Studio.Designer.Services.Implementation;

/// <summary>
/// Relevant application metadata functions
/// </summary>
public class ApplicationMetadataService : IApplicationMetadataService
{
    private const string EnableFileScanPropertyName = "enableFileScan";
    private const string ApplicationMetadataFilePath = "App/config/applicationmetadata.json";

    // Matches how Designer writes applicationmetadata.json, so committing a status keeps the file's formatting
    private static readonly System.Text.Json.JsonSerializerOptions s_repositoryJsonOptions = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly ILogger<ApplicationMetadataService> _logger;
    private readonly IAltinnStorageAppMetadataClient _storageAppMetadataClient;
    private readonly IAltinnGitRepositoryFactory _altinnGitRepositoryFactory;
    private readonly IHttpContextAccessor _httpContextAccessor;
    private readonly IGiteaClient _giteaClient;
    private readonly IAppVersionService _appVersionService;

    /// <summary>
    /// Constructor
    /// </summary>
    /// <param name="logger">ILogger of type ApplicationMetadataService</param>
    /// <param name="storageAppMetadataClient">IAltinnStorageAppMetadataClient</param>
    /// <param name="altinnGitRepositoryFactory">Opens the files of checkouts to read.</param>
    /// <param name="httpContextAccessor">The http context accessor</param>
    /// <param name="giteaClient">The gitea client</param>
    /// <param name="appVersionService">The app version service</param>
    public ApplicationMetadataService(
        ILogger<ApplicationMetadataService> logger,
        IAltinnStorageAppMetadataClient storageAppMetadataClient,
        IAltinnGitRepositoryFactory altinnGitRepositoryFactory,
        IHttpContextAccessor httpContextAccessor,
        IGiteaClient giteaClient,
        IAppVersionService appVersionService
    )
    {
        _logger = logger;
        _storageAppMetadataClient = storageAppMetadataClient;
        _altinnGitRepositoryFactory = altinnGitRepositoryFactory;
        _httpContextAccessor = httpContextAccessor;
        _giteaClient = giteaClient;
        _appVersionService = appVersionService;
    }

    /// <inheritdoc/>
    public async Task UpdateAppTitleInAppMetadata(IAppFiles files, string languageId, string title)
    {
        ApplicationMetadata appMetadata = await files.GetApplicationMetadata();

        Dictionary<string, string> titles = appMetadata.Title;
        if (titles.ContainsKey(languageId))
        {
            titles[languageId] = title;
        }
        else
        {
            titles.Add(languageId, title);
        }

        appMetadata.Title = titles;

        await UpdateApplicationMetaDataLocally(files, appMetadata);
    }

    /// <inheritdoc/>
    public async Task UpdateApplicationMetaDataLocally(IAppFiles files, ApplicationMetadata applicationMetadata)
    {
        string developer = AuthenticationHelper.GetDeveloperUserName(_httpContextAccessor.HttpContext);
        await files.SaveApplicationMetadata(applicationMetadata);
    }

    /// <inheritdic />
    public async Task<ServiceConfiguration> GetAppMetadataConfigAsync(string org, string app)
    {
        string developer = AuthenticationHelper.GetDeveloperUserName(_httpContextAccessor.HttpContext);
        IAppFilesReader altinnAppGitRepository = _altinnGitRepositoryFactory.GetAltinnAppGitRepository(
            org,
            app,
            developer
        );
        try
        {
            ServiceConfiguration serviceConfiguration = await altinnAppGitRepository.GetAppMetadataConfig();
            return serviceConfiguration;
        }
        catch (FileNotFoundException)
        {
            ServiceConfiguration serviceConfiguration = new() { RepositoryName = app, ServiceName = app };
            return serviceConfiguration;
        }
    }

    /// <inheritdic />
    public async Task UpdateAppMetadataConfigAsync(IAppFiles files, ServiceConfiguration serviceConfiguration)
    {
        string developer = AuthenticationHelper.GetDeveloperUserName(_httpContextAccessor.HttpContext);
        await files.SaveAppMetadataConfig(serviceConfiguration);
    }

    /// <summary>
    /// Creates the application metadata file
    /// </summary>
    /// <param name="files">The files to change.</param>
    /// <param name="appTitle">The application title in default language (nb), e.g. "App name with spaces"</param>
    public async Task CreateApplicationMetadata(IAppFiles files, string appTitle)
    {
        string developer = AuthenticationHelper.GetDeveloperUserName(_httpContextAccessor.HttpContext);
        AltinnRepoEditingContext editingContext = AltinnRepoEditingContext.FromOrgRepoDeveloper(
            files.EditingContext.Org,
            files.EditingContext.Repo,
            developer
        );
        string id = ApplicationHelper.GetFormattedApplicationId(files.EditingContext.Org, files.EditingContext.Repo);
        DataType modelDataType = new()
        {
            Id = "model",
            AllowedContentTypes = new List<string>() { "application/xml" },
            AppLogic = new ApplicationLogic()
            {
                AutoCreate = true,
                ClassRef = "Altinn.App.Models.model.model",
                AllowAnonymousOnStateless = false,
                AutoDeleteOnProcessEnd = false,
            },
            MaxCount = 1,
            MinCount = 1,
            EnableFileScan = false,
            ValidationErrorOnPendingFileScan = false,
        };
        modelDataType.BindToTask("Task_1", _appVersionService.IsV9App(editingContext));
        ApplicationMetadata appMetadata = new(id)
        {
            Id = id,
            VersionId = null,
            Org = files.EditingContext.Org,
            Created = DateTime.UtcNow,
            CreatedBy = developer,
            LastChanged = DateTime.UtcNow,
            LastChangedBy = developer,
            Title = new Dictionary<string, string> { { "nb", appTitle ?? files.EditingContext.Repo } },
            DataTypes = new List<DataType>
            {
                new()
                {
                    Id = "ref-data-as-pdf",
                    AllowedContentTypes = new List<string>() { "application/pdf" },
                },
                modelDataType,
            },
            PartyTypesAllowed = new PartyTypesAllowed(),
        };

        await UpdateApplicationMetaDataLocally(files, appMetadata);
    }

    /// <inheritdoc/>
    public async Task SetCoreProperties(IAppFiles files, string appTitle)
    {
        DateTime now = DateTime.UtcNow;
        string developer = AuthenticationHelper.GetDeveloperUserName(_httpContextAccessor.HttpContext);

        var appMetadata = await files.GetApplicationMetadata();
        string id = ApplicationHelper.GetFormattedApplicationId(files.EditingContext.Org, files.EditingContext.Repo);

        appMetadata.Org = files.EditingContext.Org;
        appMetadata.Id = id;
        appMetadata.Title = new Dictionary<string, string> { { "nb", appTitle ?? files.EditingContext.Repo } };
        appMetadata.Created = now;
        appMetadata.CreatedBy = developer;
        appMetadata.LastChanged = now;
        appMetadata.LastChangedBy = developer;
        await UpdateApplicationMetaDataLocally(files, appMetadata);
    }

    /// <inheritdoc/>
    public async Task AddMetadataForAttachment(IAppFiles files, string applicationMetadata)
    {
        DataType attachmentDataType = DeserializeNewAttachmentDataType(applicationMetadata);
        ApplicationMetadata existingApplicationMetadata = await files.GetApplicationMetadata();
        existingApplicationMetadata.DataTypes.Add(attachmentDataType);

        await UpdateApplicationMetaDataLocally(files, existingApplicationMetadata);
    }

    private static DataType DeserializeNewAttachmentDataType(string attachmentMetadataJson)
    {
        JObject attachmentMetadata = JObject.Parse(attachmentMetadataJson);

        attachmentMetadata[EnableFileScanPropertyName] = GetEnableFileScanOrDefault(attachmentMetadata);
        return attachmentMetadata.ToObject<DataType>();
    }

    /// <inheritdoc/>
    public async Task UpdateMetadataForAttachment(IAppFiles files, string applicationMetadata)
    {
        JObject attachmentMetadata = JObject.Parse(applicationMetadata);
        string attachmentId = attachmentMetadata.GetValue("id")?.Value<string>();
        if (string.IsNullOrEmpty(attachmentId))
        {
            throw new ArgumentException("Attachment metadata must contain an id.");
        }

        ApplicationMetadata existingApplicationMetadata = await files.GetApplicationMetadata();
        DataType applicationForm =
            existingApplicationMetadata.DataTypes.FirstOrDefault(m => m.Id == attachmentId)
            ?? new DataType { EnableFileScan = GetEnableFileScanOrDefault(attachmentMetadata) };
        applicationForm.AllowedContentTypes = [];

        if (attachmentMetadata.GetValue("fileType") != null)
        {
            string fileTypes = attachmentMetadata.GetValue("fileType")!.Value<string>();
            string[] fileType = fileTypes.Split(",");

            foreach (string type in fileType)
            {
                applicationForm.AllowedContentTypes.Add(MimeTypeMap.GetMimeType(type.Trim()));
            }
        }

        applicationForm.Id = attachmentId;
        applicationForm.MaxCount = attachmentMetadata.GetValue("maxCount")?.Value<int?>() ?? 0;
        applicationForm.MinCount = attachmentMetadata.GetValue("minCount")?.Value<int?>() ?? 0;
        applicationForm.MaxSize = attachmentMetadata.GetValue("maxSize")?.Value<int?>();

        await DeleteMetadataForAttachment(files, attachmentId);
        string metadataAsJson = JsonConvert.SerializeObject(applicationForm);
        await AddMetadataForAttachment(files, metadataAsJson);
    }

    private static bool GetEnableFileScanOrDefault(JObject attachmentMetadata) =>
        attachmentMetadata.GetValue(EnableFileScanPropertyName, StringComparison.OrdinalIgnoreCase)?.Value<bool?>()
        ?? true;

    /// <inheritdoc/>
    public async Task<bool> DeleteMetadataForAttachment(IAppFiles files, string id)
    {
        try
        {
            ApplicationMetadata existingApplicationMetadata = await files.GetApplicationMetadata();

            if (existingApplicationMetadata.DataTypes != null)
            {
                DataType removeForm = existingApplicationMetadata.DataTypes.Find(m => m.Id == id);
                existingApplicationMetadata.DataTypes.Remove(removeForm);
            }

            await UpdateApplicationMetaDataLocally(files, existingApplicationMetadata);
        }
        catch
        {
            return false;
        }

        return true;
    }

    /// <inheritdoc />
    public async Task UpdateApplicationMetadataInStorageAsync(
        string org,
        string app,
        string appMetadataJson,
        string shortCommitId,
        string envName,
        AppStatus appStatus,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        await UpdateApplicationMetadataInStorage(org, app, appMetadataJson, envName, shortCommitId, appStatus);
    }

    public async Task<ApplicationMetadata> GetApplicationMetadataFromRepository(string org, string app)
    {
        string developer = AuthenticationHelper.GetDeveloperUserName(_httpContextAccessor.HttpContext);
        IAppFilesReader altinnAppGitRepository = _altinnGitRepositoryFactory.GetAltinnAppGitRepository(
            org,
            app,
            developer
        );
        ApplicationMetadata applicationMetadata = await altinnAppGitRepository.GetApplicationMetadata();
        return applicationMetadata;
    }

    /// <summary>
    /// Returns the application metadata for an application on a specific commitId
    /// </summary>
    /// <param name="org">Unique identifier of the organization responsible for the app.</param>
    /// <param name="app">Application identifier which is unique within an organization.</param>
    /// <param name="referenceId">The name of the commit/branch/tag. Default the repository’s default branch</param>
    /// <returns>The application metadata for an application.</returns>
    public async Task<string> GetApplicationMetadataJsonFromSpecificReference(
        string org,
        string app,
        string referenceId
    )
    {
        FileSystemObject file = await GetApplicationMetadataFileFromSpecificReference(org, app, referenceId);
        return await DecodeFileContent(file);
    }

    /// <inheritdoc />
    public async Task<string> CommitAppStatusAsync(
        string org,
        string app,
        string branch,
        string baseCommitId,
        AppStatus appStatus,
        CancellationToken cancellationToken = default
    )
    {
        FileSystemObject file = await GetApplicationMetadataFileFromSpecificReference(
            org,
            app,
            baseCommitId,
            cancellationToken
        );
        string appMetadataJson = await DecodeFileContent(file);
        if (ApplicationMetadataJsonHelper.GetStatus(appMetadataJson) == appStatus)
        {
            return baseCommitId;
        }

        string latestCommitId = await _giteaClient.GetLatestCommitOnBranch(org, app, branch, cancellationToken);
        if (!string.Equals(latestCommitId, baseCommitId, StringComparison.OrdinalIgnoreCase))
        {
            throw new HttpRequestWithStatusException(
                $"The app status can only be set on the latest commit on {branch}."
            )
            {
                StatusCode = HttpStatusCode.Conflict,
            };
        }

        string updatedAppMetadataJson = ApplicationMetadataJsonHelper.SetStatus(
            appMetadataJson,
            appStatus,
            s_repositoryJsonOptions
        );
        if (appMetadataJson.EndsWith('\n'))
        {
            updatedAppMetadataJson += "\n";
        }

        return await _giteaClient.UpdateFileAsync(
            org,
            app,
            ApplicationMetadataFilePath,
            updatedAppMetadataJson,
            file.Sha,
            branch,
            $"Set app status to {appStatus}",
            cancellationToken
        );
    }

    private async Task<FileSystemObject> GetApplicationMetadataFileFromSpecificReference(
        string org,
        string app,
        string referenceId,
        CancellationToken cancellationToken = default
    )
    {
        FileSystemObject file = await _giteaClient.GetFileAsync(
            org,
            app,
            ApplicationMetadataFilePath,
            referenceId,
            cancellationToken
        );
        if (string.IsNullOrEmpty(file?.Content))
        {
            throw new NotFoundHttpRequestException("There is no ApplicationMetadata file in repo.");
        }

        return file;
    }

    private static async Task<string> DecodeFileContent(FileSystemObject file)
    {
        // Passing the file content through a MemoryStream to deal with potential BOM issues
        using var fileStream = new MemoryStream(Convert.FromBase64String(file.Content));
        using StreamReader utf8Reader = new(fileStream, Encoding.UTF8);
        return await utf8Reader.ReadToEndAsync();
    }

    public bool ApplicationMetadataExistsInRepository(string org, string app)
    {
        string developer = AuthenticationHelper.GetDeveloperUserName(_httpContextAccessor.HttpContext);
        IAppFilesReader altinnAppGitRepository = _altinnGitRepositoryFactory.GetAltinnAppGitRepository(
            org,
            app,
            developer
        );
        return altinnAppGitRepository.ApplicationMetadataExists();
    }

    private async Task UpdateApplicationMetadataInStorage(
        string org,
        string app,
        string applicationMetadataJson,
        string envName,
        string shortCommitId,
        AppStatus appStatus
    )
    {
        applicationMetadataJson = ApplicationMetadataJsonHelper.SetId(applicationMetadataJson, id: $"{org}/{app}");
        applicationMetadataJson = ApplicationMetadataJsonHelper.SetVersionId(
            applicationMetadataJson,
            versionId: shortCommitId
        );
        applicationMetadataJson = ApplicationMetadataJsonHelper.SetStatus(applicationMetadataJson, appStatus);

        await _storageAppMetadataClient.UpsertApplicationMetadata(org, app, applicationMetadataJson, envName);
    }
}
