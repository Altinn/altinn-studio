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

    /// <inheritdoc/>
    public async Task SaveProcessDefinitionAsync(
        IAppFiles files,
        Stream bpmnStream,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        await files.SaveProcessDefinitionFile(bpmnStream, cancellationToken);
    }

    /// <inheritdoc/>
    public async Task UpdateTaskId(
        IAppFiles files,
        string oldId,
        string newId,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        XDocument processDefinition;
        await using (Stream processDefinitionStream = files.GetProcessDefinitionFile())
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
        await files.SaveProcessDefinitionFile(outputStream, cancellationToken);
    }

    /// <inheritdoc/>
    public async Task<bool> UpdateSubformUiFolder(
        IAppFiles files,
        string uiFolder,
        string? newUiFolder,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        XDocument processDefinition;
        await using (Stream processDefinitionStream = files.GetProcessDefinitionFile())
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
        await files.SaveProcessDefinitionFile(outputStream, cancellationToken);
        return true;
    }

    /// <inheritdoc/>
    public Stream GetProcessDefinitionStream(AltinnRepoEditingContext altinnRepoEditingContext)
    {
        IAppFilesReader altinnAppGitRepository = _altinnGitRepositoryFactory.GetAltinnAppGitRepository(
            altinnRepoEditingContext.Org,
            altinnRepoEditingContext.Repo,
            altinnRepoEditingContext.Developer
        );
        return altinnAppGitRepository.GetProcessDefinitionFile();
    }

    public async Task AddDataTypeToApplicationMetadataAsync(
        IAppFiles files,
        string dataTypeId,
        string taskId,
        List<string>? allowedContributors,
        List<string>? allowedContentTypes = null,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        ApplicationMetadata applicationMetadata = await files.GetApplicationMetadata(cancellationToken);
        if (!applicationMetadata.DataTypes.Exists(dataType => dataType.Id == dataTypeId))
        {
            var dataTypeToAdd = new DataType
            {
                Id = dataTypeId,
                AllowedContentTypes =
                    allowedContentTypes?.Count > 0 ? allowedContentTypes : new List<string> { "application/json" },
                MaxCount = 1,
            };

            bool isV9App = _appVersionService.IsV9App(files.EditingContext);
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

        await files.SaveApplicationMetadata(applicationMetadata);
    }

    public async Task DeleteDataTypeFromApplicationMetadataAsync(
        IAppFiles files,
        string dataTypeId,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        ApplicationMetadata applicationMetadata = await files.GetApplicationMetadata(cancellationToken);
        applicationMetadata.DataTypes.RemoveAll(dataType => dataType.Id == dataTypeId);
        await files.SaveApplicationMetadata(applicationMetadata);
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
}
