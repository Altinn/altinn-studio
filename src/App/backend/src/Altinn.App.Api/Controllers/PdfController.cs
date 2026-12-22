using Altinn.App.Api.Infrastructure.RateLimiting;
using Altinn.App.Core.Constants;
using Altinn.App.Core.Features;
using Altinn.App.Core.Features.Auth;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Internal.Data;
using Altinn.App.Core.Internal.Instances;
using Altinn.App.Core.Internal.Pdf;
using Altinn.App.Core.Internal.Process;
using Altinn.App.Core.Internal.Process.Elements;
using Altinn.App.Core.Internal.Process.Elements.AltinnExtensionProperties;
using Altinn.App.Core.Internal.Process.Elements.Base;
using Altinn.App.Core.Internal.Process.ProcessTasks.ServiceTasks;
using Altinn.Platform.Storage.Interface.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Altinn.App.Api.Controllers;

/// <summary>
/// Handles PDF related operations
/// </summary>
[Authorize]
[ApiController]
internal class PdfController : ControllerBase
{
    private readonly IInstanceClient _instanceClient;
    private readonly IPdfService _pdfService;
    private readonly IProcessReader _processReader;
    private readonly IAuthenticationContext _authenticationContext;
    private readonly IAppResources _appResources;
    private readonly IAppMetadata _appMetadata;
    private readonly IDataElementAccessChecker _dataElementAccessChecker;

    /// <summary>
    /// Initializes a new instance of the <see cref="PdfController"/> class.
    /// </summary>
    /// <param name="instanceClient">The instance client</param>
    /// <param name="pdfService">The PDF service</param>
    /// <param name="processReader">The process reader</param>
    /// <param name="authenticationContext">The authentication context, for the user's language</param>
    /// <param name="appResources">The app resources, for the UI folder a subform PDF service task renders</param>
    /// <param name="appMetadata">The app metadata, for the data type PDF service tasks store PDFs in</param>
    /// <param name="dataElementAccessChecker">Checks whether the user may read the PDFs that PDF service tasks store</param>
    public PdfController(
        IInstanceClient instanceClient,
        IPdfService pdfService,
        IProcessReader processReader,
        IAuthenticationContext authenticationContext,
        IAppResources appResources,
        IAppMetadata appMetadata,
        IDataElementAccessChecker dataElementAccessChecker
    )
    {
        _instanceClient = instanceClient;
        _pdfService = pdfService;
        _processReader = processReader;
        _authenticationContext = authenticationContext;
        _appResources = appResources;
        _appMetadata = appMetadata;
        _dataElementAccessChecker = dataElementAccessChecker;
    }

    /// <summary>
    /// Generate a preview of the PDF for the current task, or for a PDF or subform PDF service task in the process
    /// </summary>
    /// <remarks>
    /// A preview of a PDF or subform PDF service task is rendered with the service owner's rights, as the task's stored
    /// PDF is, when the user may read the stored PDFs. Other previews are rendered with the user's rights.
    /// </remarks>
    /// <param name="org">unique identifier of the organization responsible for the app</param>
    /// <param name="app">application identifier which is unique within an organization</param>
    /// <param name="instanceOwnerPartyId">unique id of the party that is the owner of the instance</param>
    /// <param name="instanceGuid">unique id to identify the instance</param>
    /// <param name="taskId">The PDF or subform PDF service task to preview, also one the instance has not reached yet. Defaults to the current task.</param>
    /// <param name="dataElementId">The subform data element to preview. Required when previewing a subform PDF service task. Without taskId, it selects the subform PDF service task for its data type.</param>
    /// <param name="language">The language of the preview, such as nb or en. Defaults to the user's language.</param>
    /// <param name="cancellationToken">Cancellation token, populated by the framework</param>
    [ProducesResponseType(typeof(FileContentResult), StatusCodes.Status200OK, "application/pdf")]
    [ProducesResponseType(typeof(string), StatusCodes.Status400BadRequest, "text/plain")]
    [ProducesResponseType(typeof(string), StatusCodes.Status404NotFound, "text/plain")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(void), StatusCodes.Status429TooManyRequests)]
    [EnableRateLimiting(PdfPreviewRateLimiterPolicy.Name)]
    [HttpGet("{org}/{app}/instances/{instanceOwnerPartyId:int}/{instanceGuid:guid}/pdf/preview")]
    public async Task<ActionResult> GetPdfPreview(
        [FromRoute] string org,
        [FromRoute] string app,
        [FromRoute] int instanceOwnerPartyId,
        [FromRoute] Guid instanceGuid,
        [FromQuery] string? taskId = null,
        [FromQuery] Guid? dataElementId = null,
        [FromQuery] string? language = null,
        CancellationToken cancellationToken = default
    )
    {
        Instance instance = await _instanceClient.GetInstance(
            app,
            org,
            instanceOwnerPartyId,
            instanceGuid,
            authenticationMethod: null,
            cancellationToken
        );
        string? currentTaskId = instance.Process?.CurrentTask?.ElementId;
        // Storage finds an instance by its id alone, so it can belong to another app
        bool belongsToThisApp = string.Equals(
            instance.AppId,
            _appMetadata.ApplicationMetadata.Id,
            StringComparison.OrdinalIgnoreCase
        );
        if (currentTaskId == null || !belongsToThisApp)
        {
            return NotFound("Did not find instance or task");
        }

        // Without a language in the request, the preview is in the user's language
        string pdfLanguage = string.IsNullOrWhiteSpace(language)
            ? await _authenticationContext.Current.GetLanguage()
            : language;

        // Callers that know only the subform, not the app's tasks
        if (taskId is null && dataElementId is not null)
        {
            string elementId = dataElementId.Value.ToString();
            DataElement? dataElement = instance.Data.Find(element => element.Id == elementId);
            if (dataElement is null)
            {
                return BadRequest("dataElementId must be the id of a data element in the instance");
            }

            List<ProcessTask> subformPdfTasks = _processReader
                .GetProcessTasks()
                .Where(processTask => IsSubformPdfTaskFor(processTask, dataElement))
                .ToList();
            if (subformPdfTasks.Count == 0)
            {
                return BadRequest($"No subform PDF service task renders data elements of type {dataElement.DataType}");
            }

            if (subformPdfTasks.Count > 1)
            {
                return BadRequest(
                    $"Several subform PDF service tasks render data elements of type {dataElement.DataType}. Add taskId to choose one"
                );
            }

            taskId = subformPdfTasks[0].Id;
        }

        // An instance at a PDF or subform PDF service task previews that task the way the service task renders it
        if (taskId is null && IsPdfOrSubformPdfServiceTask(_processReader.GetFlowElement(currentTaskId)))
        {
            taskId = currentTaskId;
        }

        if (taskId is null)
        {
            byte[] pdfContent = await _pdfService.GeneratePdf(
                instance,
                currentTaskId,
                pdfLanguage,
                isPreview: true,
                cancellationToken: cancellationToken
            );
            return File(pdfContent, "application/pdf");
        }

        if (_processReader.GetFlowElement(taskId) is not ProcessTask task)
        {
            return NotFound("Did not find task");
        }

        // Render the task the same way its PDF service task would
        AltinnTaskExtension? taskExtension = task.ExtensionElements?.TaskExtension;
        if (taskExtension?.TaskType == AltinnTaskTypes.Pdf)
        {
            byte[] pdfPreview = await _pdfService.GeneratePdf(
                instance,
                taskId,
                pdfLanguage,
                taskExtension.PdfConfiguration?.AutoPdfTaskIds,
                isPreview: true,
                authenticationMethod: await GetPreviewAuthenticationMethod(instance),
                cancellationToken: cancellationToken
            );
            return File(pdfPreview, "application/pdf");
        }

        if (taskExtension?.TaskType != AltinnTaskTypes.SubformPdf)
        {
            return BadRequest("taskId must identify a PDF or subform PDF service task");
        }

        // Like the service task, only render an entry of the subform UI folder's data type
        ValidAltinnSubformPdfConfiguration subformConfig = (
            taskExtension.SubformPdfConfiguration
            ?? throw new ApplicationConfigException(
                "The subformPdfConfig node is missing in the subform pdf process task configuration."
            )
        ).Validate();
        string subformDataType = SubformPdfServiceTask.GetSubformDataType(_appResources, subformConfig);

        string? subformId = dataElementId?.ToString();
        DataElement? subform = instance.Data.Find(element => element.Id == subformId);
        if (subform is null || !SubformPdfServiceTask.GeneratesPdfFor(_appResources, subformConfig, subform))
        {
            return BadRequest($"dataElementId must be the id of a data element of type {subformDataType}");
        }

        byte[] subformPreview = await _pdfService.GenerateSubformPdf(
            instance,
            taskId,
            new SubformPdfContext(subformConfig.SubformUiFolder, subform.Id),
            pdfLanguage,
            isPreview: true,
            authenticationMethod: await GetPreviewAuthenticationMethod(instance),
            cancellationToken: cancellationToken
        );
        return File(subformPreview, "application/pdf");
    }

    /// <summary>
    /// Whose rights a preview of a PDF or subform PDF service task is rendered with: the service owner's, or null for
    /// the user's own.
    /// </summary>
    /// <remarks>
    /// The service task stores its PDF as the service owner, who can read data the user cannot. Only users who may read
    /// the stored PDFs may see that data, so only their preview is rendered with the same rights as the stored PDF. For
    /// anyone else, a preview as the service owner would show them what the stored PDF keeps from them.
    /// </remarks>
    private async Task<StorageAuthenticationMethod?> GetPreviewAuthenticationMethod(Instance instance)
    {
        DataType? storedPdfDataType = _appMetadata.ApplicationMetadata.DataTypes.Find(dataType =>
            string.Equals(dataType.Id, PdfService.PdfElementType, StringComparison.Ordinal)
        );
        bool userMayReadStoredPdfs =
            storedPdfDataType is not null && await _dataElementAccessChecker.CanRead(instance, storedPdfDataType);
        return userMayReadStoredPdfs ? StorageAuthenticationMethod.ServiceOwner() : null;
    }

    private static bool IsPdfOrSubformPdfServiceTask(ProcessElement? element) =>
        element
            is ProcessTask
            {
                ExtensionElements.TaskExtension.TaskType: AltinnTaskTypes.Pdf or AltinnTaskTypes.SubformPdf,
            };

    private bool IsSubformPdfTaskFor(ProcessTask task, DataElement dataElement) =>
        task.ExtensionElements?.TaskExtension
            is { TaskType: AltinnTaskTypes.SubformPdf, SubformPdfConfiguration: AltinnSubformPdfConfiguration config }
        && SubformPdfServiceTask.GeneratesPdfFor(_appResources, config.Validate(), dataElement);
}
