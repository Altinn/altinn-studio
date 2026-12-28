using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Altinn.App.Api.Extensions;
using Altinn.App.Api.Models;
using Altinn.App.Core.Features;
using Altinn.App.Core.Internal.Data;
using Altinn.App.Core.Internal.Storage;
using Altinn.App.Core.Internal.Validation;
using Altinn.App.Core.Models;
using Altinn.App.Core.Models.Result;
using Altinn.App.Core.Models.Validation;
using Altinn.Platform.Storage.Interface.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;

namespace Altinn.App.Api.Helpers.Patch;

/// <summary>
/// Service for applying patches to form data elements
/// </summary>
internal class InternalPatchService
{
    private readonly IHostEnvironment _hostingEnvironment;
    private readonly InstanceDataUnitOfWorkInitializer _instanceDataUnitOfWorkInitializer;
    private readonly AppImplementationFactory _appImplementationFactory;
    private readonly Telemetry? _telemetry;
    private readonly IValidationService _validationService;
    private readonly ILogger<InternalPatchService> _logger;

    private static readonly JsonSerializerOptions _jsonSerializerOptions = new()
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        PropertyNameCaseInsensitive = true,
    };

    /// <summary>
    /// Creates a new instance of the <see cref="InternalPatchService"/> class
    /// </summary>
    public InternalPatchService(
        IValidationService validationService,
        IHostEnvironment hostingEnvironment,
        IServiceProvider serviceProvider,
        Telemetry? telemetry = null
    )
    {
        _validationService = validationService;
        _hostingEnvironment = hostingEnvironment;
        _instanceDataUnitOfWorkInitializer = serviceProvider.GetRequiredService<InstanceDataUnitOfWorkInitializer>();
        _appImplementationFactory = serviceProvider.GetRequiredService<AppImplementationFactory>();
        _logger =
            serviceProvider.GetService<ILogger<InternalPatchService>>() ?? NullLogger<InternalPatchService>.Instance;
        _telemetry = telemetry;
    }

    /// <summary>
    /// Applies a patch to a Form Data element
    /// </summary>
    public Task<ServiceResult<DataPatchResult, ProblemDetails>> ApplyPatches(
        Instance instance,
        Dictionary<Guid, List<JsonPatchOperation>> patches,
        string? language,
        List<string>? ignoredValidators
    ) =>
        ApplyPatches(
            instance,
            StorageVersionMetadata.Empty,
            patches,
            language,
            ignoredValidators,
            expectedProcessStateVersion: null
        );

    internal async Task<ServiceResult<DataPatchResult, ProblemDetails>> ApplyPatches(
        Instance instance,
        StorageVersionMetadata versions,
        Dictionary<Guid, List<JsonPatchOperation>> patches,
        string? language,
        List<string>? ignoredValidators,
        int? expectedProcessStateVersion
    )
    {
        // One count per patch request, whether it applied or not, so the failure rate is the share with error.type.
        var applied = false;
        try
        {
            var result = await ApplyPatchesCore(
                instance,
                versions,
                patches,
                language,
                ignoredValidators,
                expectedProcessStateVersion
            );
            applied = result.Success;
            return result;
        }
        finally
        {
            _telemetry?.DataPatched(applied ? Telemetry.Data.PatchResult.Success : Telemetry.Data.PatchResult.Error);
        }
    }

    private async Task<ServiceResult<DataPatchResult, ProblemDetails>> ApplyPatchesCore(
        Instance instance,
        StorageVersionMetadata versions,
        Dictionary<Guid, List<JsonPatchOperation>> patches,
        string? language,
        List<string>? ignoredValidators,
        int? expectedProcessStateVersion
    )
    {
        using var activity = _telemetry?.StartDataPatchActivity(instance);
        var taskId = instance.Process.CurrentTask.ElementId;

        var dataAccessor = await _instanceDataUnitOfWorkInitializer.Init(instance, versions, taskId, language);

        if (expectedProcessStateVersion is { } expectedVersion)
        {
            int? actualVersion = dataAccessor.StorageVersions.ProcessStateVersion;
            if (actualVersion is null)
            {
                var instanceIdentifier = new InstanceIdentifier(instance);
                _logger.LogDebug(
                    "Skipping expected process-state version admission check for instance {altinn.instance.owner.party.id}/{altinn.instance.guid} because the current version is unavailable",
                    instanceIdentifier.InstanceOwnerPartyId,
                    instanceIdentifier.InstanceGuid
                );
            }
            else if (expectedVersion != actualVersion.Value)
            {
                throw new ProcessStateStaleException(expectedVersion, actualVersion.Value);
            }
        }

        List<FormDataChange> changesAfterPatch = [];

        foreach (var (dataElementGuid, jsonPatch) in patches)
        {
            var dataElement = instance.Data.Find(d => d.Id == dataElementGuid.ToString());

            if (dataElement is null)
            {
                return new ProblemDetails()
                {
                    Title = "Unknown data element to patch",
                    Detail = $"Data element with id {dataElementGuid} not found in instance",
                    Status = StatusCodes.Status404NotFound,
                };
            }

            DataElementIdentifier dataElementIdentifier = dataElement;

            var formData = await dataAccessor.GetFormDataWrapper(dataElementIdentifier); // TODO: Fetch data in parallel
            var oldModel = formData.BackingData<object>();
            var oldModelNode = JsonSerializer.SerializeToNode(oldModel);
            var (patchedModelNode, patchError) = ToPatchedModel(
                JsonPatchApplier.Apply(jsonPatch, oldModelNode),
                oldModel,
                dataElementGuid
            );
            if (patchError is not null)
            {
                return patchError;
            }

            var newModelResult = DeserializeModel(oldModel.GetType(), patchedModelNode);
            if (!newModelResult.Success)
            {
                return new ProblemDetails()
                {
                    Title = "Patch operation did not deserialize",
                    Type = "https://datatracker.ietf.org/doc/html/rfc6902/",
                    Detail = newModelResult.Error,
                    Status = StatusCodes.Status422UnprocessableEntity,
                };
            }

            var newModel = newModelResult.Ok;
            var dataType = dataAccessor.GetDataType(dataElementIdentifier);
            // Reset dataAccessor to provide the patched model.
            formData.ReplaceBackingData(newModel);

            changesAfterPatch.Add(
                new FormDataChange(
                    type: ChangeType.Updated,
                    dataElement: dataElement,
                    contentType: dataElement.ContentType,
                    dataType: dataType,
                    previousFormDataWrapper: FormDataWrapperFactory.Create(oldModel, dataType, dataElement),
                    currentFormDataWrapper: formData,
                    previousBinaryData: await dataAccessor.GetBinaryData(dataElementIdentifier),
                    currentBinaryData: null // Set this after DataProcessors have run
                )
            );
        }

        await RunDataProcessors(
            dataAccessor,
            new DataElementChanges(changesAfterPatch),
            taskId: instance.Process.CurrentTask.ElementId,
            language
        );

        if (dataAccessor.GetAbandonResponse() is { } abandonResponse)
        {
            return abandonResponse;
        }

        // Get all changes to data elements by comparing the serialized values
        var changes = dataAccessor.GetDataElementChanges(initializeAltinnRowId: true);
        await dataAccessor.SaveChanges(changes);

        var validationIssues = await _validationService.ValidateIncrementalFormData(
            dataAccessor,
            instance.Process.CurrentTask.ElementId,
            changes,
            ignoredValidators
        );

        if (_hostingEnvironment.IsDevelopment())
        {
            // Ensure that validation did not change the data elements
            dataAccessor.VerifyDataElementsUnchangedSincePreviousChanges(changes);
        }

        var formDataChanges = changes.FormDataChanges.ToList();

        // Ensure that all data elements that were patched are included in the updated data
        // (even if they were not changed or the change was reverted by dataProcessor)
        foreach (var patchedElementGuid in patches.Keys)
        {
            var patchedElementId = patchedElementGuid.ToString();
            if (formDataChanges.TrueForAll(c => c.DataElement?.Id != patchedElementId))
            {
                // The element from the patch was not included in the changes, so add it
                var dataElement = instance.Data.Find(d => d.Id == patchedElementId);
                if (dataElement is not null)
                {
                    // Create a change with the current data of the unchanged element
                    formDataChanges.Add(
                        new FormDataChange(
                            type: ChangeType.Updated,
                            dataElement: dataElement,
                            contentType: dataElement.ContentType,
                            dataType: dataAccessor.GetDataType(dataElement),
                            previousFormDataWrapper: await dataAccessor.GetFormDataWrapper(dataElement),
                            currentFormDataWrapper: await dataAccessor.GetFormDataWrapper(dataElement),
                            previousBinaryData: await dataAccessor.GetBinaryData(dataElement),
                            currentBinaryData: await dataAccessor.GetBinaryData(dataElement)
                        )
                    );
                }
            }
        }

        return new DataPatchResult
        {
            Instance = instance,
            FormDataChanges = new DataElementChanges(formDataChanges),
            ValidationIssues = validationIssues,
        };
    }

    /// <summary>
    /// Runs incremental validation on the changes.
    /// </summary>
    public async Task<List<ValidationSourcePair>> RunIncrementalValidation(
        IInstanceDataAccessor dataAccessor,
        string taskId,
        DataElementChanges changes,
        List<string>? ignoredValidators
    )
    {
        return await _validationService.ValidateIncrementalFormData(dataAccessor, taskId, changes, ignoredValidators);
    }

    /// <summary>
    /// Runs <see cref="IDataProcessor.ProcessDataWrite"/> and <see cref="IDataWriteProcessor.ProcessDataWrite"/> on the changes.
    /// </summary>
    public async Task RunDataProcessors(
        IInstanceDataMutator dataMutator,
        DataElementChanges changes,
        string taskId,
        string? language
    )
    {
        var dataProcessors = _appImplementationFactory.GetAll<IDataProcessor>();
        foreach (var dataProcessor in dataProcessors)
        {
            foreach (var change in changes.FormDataChanges)
            {
                if (change.Type != ChangeType.Updated)
                {
                    // Don't run IDataProcessor on created or deleted data elements for backwards compatibility
                    continue;
                }
                using var processWriteActivity = _telemetry?.StartDataProcessWriteActivity();
                try
                {
                    await dataProcessor.ProcessDataWrite(
                        dataMutator.Instance,
                        change.DataElementIdentifier.Guid,
                        change.CurrentFormData,
                        change.PreviousFormData,
                        language
                    );
                }
                catch (Exception e)
                {
                    processWriteActivity?.Errored(e);
                    throw;
                }
            }
        }

        var dataWriteProcessors = _appImplementationFactory.GetAll<IDataWriteProcessor>();
        foreach (var dataWriteProcessor in dataWriteProcessors)
        {
            using var processWriteActivity = _telemetry?.StartDataProcessWriteActivity();
            try
            {
                await dataWriteProcessor.ProcessDataWrite(dataMutator, taskId, changes, language);
            }
            catch (Exception e)
            {
                processWriteActivity?.Errored(e);
                throw;
            }
        }
    }

    /// <summary>
    /// Maps the outcome of applying a patch to the patched model, or to the problem the API answers with.
    /// </summary>
    private static (JsonNode? PatchedModelNode, DataPatchError? Error) ToPatchedModel(
        JsonPatchApplyResult outcome,
        object oldModel,
        Guid dataElementGuid
    ) =>
        outcome switch
        {
            JsonPatchApplied applied => (applied.Document, (DataPatchError?)null),
            JsonPatchFailed failed => (
                (JsonNode?)null,
                new DataPatchError()
                {
                    Title = failed.IsTestFailure ? "Precondition in patch failed" : "Patch Operation Failed",
                    Detail = failed.Message,
                    Type = "https://datatracker.ietf.org/doc/html/rfc6902/",
                    Status = failed.IsTestFailure
                        ? StatusCodes.Status409Conflict
                        : StatusCodes.Status422UnprocessableEntity,
                    PreviousModel = oldModel,
                    DataElementId = dataElementGuid,
                    PatchOperationIndex = failed.OperationIndex,
                }
            ),
        };

    private static ServiceResult<object, string> DeserializeModel(Type type, JsonNode? patchResult)
    {
        try
        {
            var model = patchResult.Deserialize(type, _jsonSerializerOptions);
            if (model is null)
            {
                return "Deserialize patched model returned null";
            }

            return model;
        }
        catch (JsonException e)
        {
            return e.Message;
        }
    }
}
