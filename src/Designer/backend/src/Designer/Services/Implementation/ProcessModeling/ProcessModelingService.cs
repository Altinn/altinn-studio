using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using System.Xml.Serialization;
using Altinn.App.Core.Internal.Process.Elements;
using Altinn.Platform.Storage.Interface.Models;
using Altinn.Studio.Designer.Helpers.Extensions;
using Altinn.Studio.Designer.Infrastructure.GitRepository;
using Altinn.Studio.Designer.Models;
using Altinn.Studio.Designer.Models.App;
using Altinn.Studio.Designer.Services.Interfaces;
using NuGet.Versioning;

namespace Altinn.Studio.Designer.Services.Implementation.ProcessModeling;

public class ProcessModelingService : IProcessModelingService
{
    private readonly IAltinnGitRepositoryFactory _altinnGitRepositoryFactory;
    private readonly IAppDevelopmentService _appDevelopmentService;
    private readonly IAppVersionService _appVersionService;
    private static readonly XNamespace AltinnProcessNamespace = "http://altinn.no/process";

    public ProcessModelingService(
        IAltinnGitRepositoryFactory altinnGitRepositoryFactory,
        IAppDevelopmentService appDevelopmentService,
        IAppVersionService appVersionService
    )
    {
        _altinnGitRepositoryFactory = altinnGitRepositoryFactory;
        _appDevelopmentService = appDevelopmentService;
        _appVersionService = appVersionService;
    }

    private string TemplatesFolderIdentifier(SemanticVersion version) =>
        string.Join(
            ".",
            nameof(Services),
            nameof(Implementation),
            nameof(ProcessModeling),
            "Templates",
            $"v{version.Major}"
        );

    /// <inheritdoc/>
    public async Task SaveProcessDefinitionAsync(
        AltinnRepoEditingContext altinnRepoEditingContext,
        Stream bpmnStream,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        AltinnAppGitRepository altinnAppGitRepository = _altinnGitRepositoryFactory.GetAltinnAppGitRepository(
            altinnRepoEditingContext.Org,
            altinnRepoEditingContext.Repo,
            altinnRepoEditingContext.Developer
        );
        await altinnAppGitRepository.SaveProcessDefinitionFileAsync(bpmnStream, cancellationToken);
    }

    /// <inheritdoc/>
    public async Task UpdateTaskId(
        AltinnRepoEditingContext altinnRepoEditingContext,
        string oldId,
        string newId,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        AltinnAppGitRepository altinnAppGitRepository = _altinnGitRepositoryFactory.GetAltinnAppGitRepository(
            altinnRepoEditingContext.Org,
            altinnRepoEditingContext.Repo,
            altinnRepoEditingContext.Developer
        );

        XDocument processDefinition;
        await using (Stream processDefinitionStream = altinnAppGitRepository.GetProcessDefinitionFile())
        {
            processDefinition = await XDocument.LoadAsync(
                processDefinitionStream,
                LoadOptions.PreserveWhitespace,
                cancellationToken
            );
        }

        // A task id is a unique token used both as the element id and in every reference to it
        // (sequenceFlow sourceRef/targetRef, bpmndi bpmnElement, etc.), so every attribute whose
        // value equals the old id must be updated.
        bool hasChanged = false;
        foreach (
            XAttribute attribute in processDefinition
                .Root!.DescendantsAndSelf()
                .Attributes()
                .Where(a => a.Value == oldId)
        )
        {
            attribute.Value = newId;
            hasChanged = true;
        }

        if (!hasChanged)
        {
            return;
        }

        await using MemoryStream outputStream = new();
        await processDefinition.SaveAsync(outputStream, SaveOptions.DisableFormatting, cancellationToken);
        outputStream.Position = 0;
        await altinnAppGitRepository.SaveProcessDefinitionFileAsync(outputStream, cancellationToken);
    }

    /// <inheritdoc/>
    public async Task<bool> UpdateSubformUiFolder(
        AltinnRepoEditingContext altinnRepoEditingContext,
        string uiFolder,
        string? newUiFolder,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        AltinnAppGitRepository altinnAppGitRepository = _altinnGitRepositoryFactory.GetAltinnAppGitRepository(
            altinnRepoEditingContext.Org,
            altinnRepoEditingContext.Repo,
            altinnRepoEditingContext.Developer
        );

        XDocument processDefinition;
        await using (Stream processDefinitionStream = altinnAppGitRepository.GetProcessDefinitionFile())
        {
            processDefinition = await XDocument.LoadAsync(
                processDefinitionStream,
                LoadOptions.PreserveWhitespace,
                cancellationToken
            );
        }

        List<XElement> references =
        [
            .. processDefinition
                .Descendants(AltinnProcessNamespace + "subformUiFolder")
                .Where(element => element.Value.Trim() == uiFolder),
        ];
        if (references.Count == 0)
        {
            return false;
        }

        foreach (XElement reference in references)
        {
            if (newUiFolder is not null)
            {
                reference.Value = newUiFolder;
                continue;
            }
            if (reference.PreviousNode is XText indentation && string.IsNullOrWhiteSpace(indentation.Value))
            {
                indentation.Remove();
            }
            reference.Remove();
        }

        await using MemoryStream outputStream = new();
        await processDefinition.SaveAsync(outputStream, SaveOptions.DisableFormatting, cancellationToken);
        outputStream.Position = 0;
        await altinnAppGitRepository.SaveProcessDefinitionFileAsync(outputStream, cancellationToken);
        return true;
    }

    /// <inheritdoc/>
    public Stream GetProcessDefinitionStream(AltinnRepoEditingContext altinnRepoEditingContext)
    {
        AltinnAppGitRepository altinnAppGitRepository = _altinnGitRepositoryFactory.GetAltinnAppGitRepository(
            altinnRepoEditingContext.Org,
            altinnRepoEditingContext.Repo,
            altinnRepoEditingContext.Developer
        );
        return altinnAppGitRepository.GetProcessDefinitionFile();
    }

    public async Task AddDataTypeToApplicationMetadataAsync(
        AltinnRepoEditingContext altinnRepoEditingContext,
        string dataTypeId,
        string taskId,
        List<string>? allowedContributors,
        List<string>? allowedContentTypes = null,
        int? minCount = null,
        int? maxCount = null,
        string? actionRequiredToRead = null,
        string? actionRequiredToWrite = null,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        AltinnAppGitRepository altinnAppGitRepository = _altinnGitRepositoryFactory.GetAltinnAppGitRepository(
            altinnRepoEditingContext.Org,
            altinnRepoEditingContext.Repo,
            altinnRepoEditingContext.Developer
        );

        ApplicationMetadata applicationMetadata = await altinnAppGitRepository.GetApplicationMetadata(
            cancellationToken
        );
        if (!applicationMetadata.DataTypes.Exists(dataType => dataType.Id == dataTypeId))
        {
            var dataTypeToAdd = new DataType
            {
                Id = dataTypeId,
                AllowedContentTypes =
                    allowedContentTypes?.Count > 0 ? allowedContentTypes : new List<string> { "application/json" },
                MinCount = minCount ?? 0,
                MaxCount = maxCount ?? 1,
                ActionRequiredToRead = actionRequiredToRead,
                ActionRequiredToWrite = actionRequiredToWrite,
            };

            bool isV9App = _appVersionService.IsV9App(altinnRepoEditingContext);
            dataTypeToAdd.BindToTask(taskId, usesTaskIds: isV9App);
            if (!isV9App)
            {
                // V8 enables legacy PDF generation when this property is omitted.
#pragma warning disable CS0618 // Required by apps using the v8 runtime
                dataTypeToAdd.EnablePdfCreation = false;
#pragma warning restore CS0618
            }

            if (allowedContributors?.Count > 0)
            {
                dataTypeToAdd.AllowedContributors = allowedContributors;
            }

            applicationMetadata.DataTypes.Add(dataTypeToAdd);
        }

        await altinnAppGitRepository.SaveApplicationMetadata(applicationMetadata);
    }

    public async Task DeleteDataTypeFromApplicationMetadataAsync(
        AltinnRepoEditingContext altinnRepoEditingContext,
        string dataTypeId,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        AltinnAppGitRepository altinnAppGitRepository = _altinnGitRepositoryFactory.GetAltinnAppGitRepository(
            altinnRepoEditingContext.Org,
            altinnRepoEditingContext.Repo,
            altinnRepoEditingContext.Developer
        );
        ApplicationMetadata applicationMetadata = await altinnAppGitRepository.GetApplicationMetadata(
            cancellationToken
        );
        applicationMetadata.DataTypes.RemoveAll(dataType => dataType.Id == dataTypeId);
        await altinnAppGitRepository.SaveApplicationMetadata(applicationMetadata);
    }

    public async Task<string> GetTaskTypeFromProcessDefinition(
        AltinnRepoEditingContext altinnRepoEditingContext,
        string layoutSetId
    )
    {
        using (Stream processDefinitionStream = GetProcessDefinitionStream(altinnRepoEditingContext))
        {
            XmlSerializer serializer = new XmlSerializer(typeof(Definitions));
            Definitions? definitions = (Definitions?)serializer.Deserialize(processDefinitionStream);
            LayoutSetConfig layoutSet = await _appDevelopmentService.GetLayoutSetConfig(
                altinnRepoEditingContext,
                layoutSetId
            );
            string? taskId = layoutSet.Tasks?.FirstOrDefault();
            return taskId is null ? string.Empty : definitions?.Process.TaskTypeOf(taskId) ?? string.Empty;
        }
    }

    private IEnumerable<string> EnumerateTemplateResources(SemanticVersion version)
    {
        return typeof(ProcessModelingService)
            .Assembly.GetManifestResourceNames()
            .Where(resourceName => resourceName.Contains(TemplatesFolderIdentifier(version)));
    }

    private Stream GetTemplateStream(SemanticVersion version, string templateName)
    {
        var templates = EnumerateTemplateResources(version).ToList();
        if (!templates.Exists(template => template.EndsWith(templateName)))
        {
            throw new FileNotFoundException("Unknown template.");
        }

        string template = templates.Single(template => template.EndsWith(templateName));
        Stream? templateStream = typeof(ProcessModelingService).Assembly.GetManifestResourceStream(template);
        if (templateStream == null)
        {
            throw new FileNotFoundException($"Template resource '{template}' not found in the assembly.");
        }

        return templateStream;
    }
}
