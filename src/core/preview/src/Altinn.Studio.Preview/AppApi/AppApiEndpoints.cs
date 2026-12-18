using System.Text.Json.Nodes;
using Altinn.Studio.Preview.Apps;
using Altinn.Studio.Preview.Sessions;
using Json.Patch;
using Microsoft.AspNetCore.Http.Features;

namespace Altinn.Studio.Preview.AppApi;

/// <summary>
/// The app backend's API, as the v8 and v9 app frontends call it, for the session's working copy. Storage, the
/// platform and the user are mocks: the instances and their form data are the session's state, and the user is
/// <see cref="MockUser"/>, who may do everything.
/// </summary>
/// <remarks>
/// The routes are the app backend's, below <c>/{sessionId}/{org}/{app}</c>. They need the session that
/// <see cref="SessionFilter"/> finds, so they belong to the public port's group.
/// </remarks>
internal static partial class AppApiEndpoints
{
    private const string Instance = "/instances/{instanceOwnerPartyId:int}/{instanceGuid:guid}";

    public static RouteGroupBuilder MapAppApi(this RouteGroupBuilder app)
    {
        // The frontend keeps the platform session alive, which preview doesn't have.
        app.MapGet("/api/authentication/keepAlive", () => Results.Ok());
        app.MapGet("/api/v1/parties", GetParties);
        // The frontend changes party when the user chooses another one in it. The session keeps the party Studio
        // chose, which the page selects again when it loads.
        app.MapPut(
            "/api/v1/parties/{partyId:int}",
            (int partyId) =>
                MockUser.PartyIds.Contains(partyId)
                    ? Results.Text("Party successfully updated")
                    : Results.BadRequest($"User {MockUser.Id} cannot represent party {partyId}.")
        );
        app.MapGet("/api/v1/texts/{language}", GetTexts);

        app.MapPost("/instances", CreateInstance);
        app.MapGet("/instances/{instanceOwnerPartyId:int}/active", () => Results.Json(Array.Empty<object>()));
        app.MapGet(Instance, GetInstance);
        app.MapGet(Instance + "/enriched", GetEnrichedInstance);
        app.MapGet(Instance + "/bootstrap-form/{uiFolder}", GetFormBootstrap);
        app.MapPatch(Instance + "/data", PatchFormData);
        app.MapPut(Instance + "/process/next", MoveProcessNext);
        MapWhatOnlyTheV8FrontendCalls(app);
        return app;
    }

    /// <summary>The parties the user may act for, or with the filter, those of them the app lets start it.</summary>
    private static IResult GetParties(HttpContext context, bool allowedToInstantiateFilter = false)
    {
        AppFiles files = Files(context);
        return Results.Json(MockUser.Parties(partyId => !allowedToInstantiateFilter || MayStart(files, partyId)));
    }

    private static IResult GetTexts(HttpContext context, string language) =>
        Files(context).TextResources(language) is { } texts ? Results.Json(texts) : Results.NotFound();

    private static async Task<IResult> CreateInstance(
        HttpContext context,
        ISessionStore sessionStore,
        TimeProvider timeProvider,
        int instanceOwnerPartyId,
        CancellationToken cancellationToken
    )
    {
        PreviewSessionFeature session = Session(context);
        AppFiles files = Files(context);
        if (!MayStart(files, instanceOwnerPartyId))
        {
            // As the app answers, which the frontend shows as the party not being allowed to start the app.
            return Results.Text(
                $"Party {instanceOwnerPartyId} is not allowed to instantiate this application "
                    + $"{session.Session.WorkingCopy.Org}/{session.Session.WorkingCopy.App}",
                statusCode: StatusCodes.Status403Forbidden
            );
        }

        AppDefinition app = AppDefinition.Read(files);
        StateChange<Instance>? created = await sessionStore.Update(
            session.Id,
            state =>
                MockInstances.Create(
                    state,
                    app,
                    session.Session.WorkingCopy.Org,
                    session.Session.WorkingCopy.App,
                    instanceOwnerPartyId,
                    timeProvider.GetUtcNow()
                ),
            cancellationToken
        );
        return created is null
            ? Results.NotFound()
            : Results.Json(InstanceResponse.From(created.Result), statusCode: StatusCodes.Status201Created);
    }

    private static async Task<IResult> GetInstance(
        HttpContext context,
        ISessionStore sessionStore,
        int instanceOwnerPartyId,
        Guid instanceGuid,
        CancellationToken cancellationToken
    ) =>
        await Find(context, sessionStore, instanceOwnerPartyId, instanceGuid, cancellationToken) is { } instance
            ? Results.Json(InstanceResponse.From(instance.Instance))
            : Results.NotFound();

    private static async Task<IResult> GetEnrichedInstance(
        HttpContext context,
        ISessionStore sessionStore,
        int instanceOwnerPartyId,
        Guid instanceGuid,
        CancellationToken cancellationToken
    ) =>
        await Find(context, sessionStore, instanceOwnerPartyId, instanceGuid, cancellationToken) is { } instance
            ? Results.Json(InstanceResponse.Enriched(instance.Instance, Files(context).Process()))
            : Results.NotFound();

    /// <summary>
    /// What the frontend needs to show a form: the folder's layouts, the schema and data of each form data element,
    /// and the app's static code lists. Preview validates nothing, so it sends no validation issues or configuration.
    /// </summary>
    private static async Task<IResult> GetFormBootstrap(
        HttpContext context,
        ISessionStore sessionStore,
        int instanceOwnerPartyId,
        Guid instanceGuid,
        string uiFolder,
        CancellationToken cancellationToken
    )
    {
        AppFiles files = Files(context);
        if (
            await Find(context, sessionStore, instanceOwnerPartyId, instanceGuid, cancellationToken) is not { } instance
            || files.Layouts(uiFolder) is not { } layouts
        )
        {
            return Results.NotFound();
        }

        Dictionary<string, DataType> formDataTypes = DataType
            .Of(files)
            .Where(dataType => dataType.IsFormData)
            .ToDictionary(dataType => dataType.Id, StringComparer.Ordinal);
        string? currentTask = instance.Instance.Process.CurrentTask?.ElementId;
        var dataModels = new JsonObject();
        foreach (DataElement element in instance.Instance.Data)
        {
            if (!formDataTypes.TryGetValue(element.DataType, out DataType? dataType))
            {
                continue;
            }

            dataModels[element.DataType] = new JsonObject
            {
                ["schema"] = files.Schema(element.DataType),
                ["initialData"] = instance.FormData.GetValueOrDefault(Guid.Parse(element.Id))?.DeepClone(),
                ["dataElementId"] = element.Id,
                ["writable"] = dataType.IsWritable(element, currentTask),
                ["expressionValidationConfig"] = null,
            };
        }

        var staticOptions = new JsonObject();
        foreach ((string optionsId, JsonNode? options) in files.Options())
        {
            if (options is JsonArray)
            {
                staticOptions[optionsId] = new JsonObject { ["options"] = options };
            }
        }

        return Results.Json(
            new JsonObject
            {
                ["layouts"] = new JsonObject(layouts.Select(layout => KeyValuePair.Create(layout.Key, layout.Value))),
                ["dataModels"] = dataModels,
                ["staticOptions"] = staticOptions,
                ["validationIssues"] = new JsonArray(),
            }
        );
    }

    private static Task<IResult> PatchFormData(
        HttpContext context,
        ISessionStore sessionStore,
        TimeProvider timeProvider,
        int instanceOwnerPartyId,
        Guid instanceGuid,
        MultiPatchRequest request,
        CancellationToken cancellationToken
    ) =>
        Patch(
            context,
            sessionStore,
            timeProvider,
            instanceOwnerPartyId,
            instanceGuid,
            [.. request.Patches.Select(item => (item.DataElementId, item.Patch))],
            (instance, newData) =>
                new MultiPatchResponse(
                    [],
                    [.. newData.Select(data => new DataModelPair(data.Key, data.Value))],
                    instance
                ),
            cancellationToken
        );

    private static async Task<IResult> Patch<TResponse>(
        HttpContext context,
        ISessionStore sessionStore,
        TimeProvider timeProvider,
        int instanceOwnerPartyId,
        Guid instanceGuid,
        IReadOnlyList<(Guid DataElementId, JsonPatch Patch)> patches,
        Func<Instance, IReadOnlyDictionary<Guid, JsonNode?>, TResponse> response,
        CancellationToken cancellationToken
    )
    {
        StateChange<(Instance Instance, PatchOutcome Outcome)?>? change = await sessionStore.Update<(
            Instance,
            PatchOutcome
        )?>(
            Session(context).Id,
            state =>
                FindIn(state, instanceOwnerPartyId, instanceGuid) is { } instance
                    ? (instance.Instance, MockInstances.Patch(instance, patches, timeProvider.GetUtcNow()))
                    : null,
            cancellationToken
        );
        if (change?.Result is not var (instanceAfter, outcome))
        {
            return Results.NotFound();
        }

        return outcome.NewData is { } newData
            ? Results.Json(response(instanceAfter, newData))
            : Results.Problem(title: outcome.Error, statusCode: StatusCodes.Status409Conflict);
    }

    private static async Task<IResult> MoveProcessNext(
        HttpContext context,
        ISessionStore sessionStore,
        TimeProvider timeProvider,
        int instanceOwnerPartyId,
        Guid instanceGuid,
        CancellationToken cancellationToken,
        bool returnInstance = false
    )
    {
        AppDefinition app = AppDefinition.Read(Files(context));
        StateChange<(Instance Instance, bool Moved)?>? change = await sessionStore.Update<(Instance, bool)?>(
            Session(context).Id,
            state =>
                FindIn(state, instanceOwnerPartyId, instanceGuid) is { } instance
                    ? (instance.Instance, MockInstances.MoveNext(instance, instanceGuid, app, timeProvider.GetUtcNow()))
                    : null,
            cancellationToken
        );
        if (change?.Result is not var (instance, moved))
        {
            return Results.NotFound();
        }

        if (!moved)
        {
            return Results.Problem(title: "The process has no task to end.", statusCode: StatusCodes.Status409Conflict);
        }

        return returnInstance
            ? Results.Json(InstanceResponse.Enriched(instance, app.Process))
            : Results.Json(EnrichedProcess.From(instance.Process, app.Process));
    }

    private static async Task<MockInstance?> Find(
        HttpContext context,
        ISessionStore sessionStore,
        int instanceOwnerPartyId,
        Guid instanceGuid,
        CancellationToken cancellationToken
    ) =>
        await sessionStore.ReadState(Session(context).Id, cancellationToken) is { } state
            ? FindIn(state, instanceOwnerPartyId, instanceGuid)
            : null;

    private static MockInstance? FindIn(MockState state, int instanceOwnerPartyId, Guid instanceGuid) =>
        state.Instances.GetValueOrDefault(instanceGuid) is { } instance
        && instance.Instance.InstanceOwner.PartyId
            == instanceOwnerPartyId.ToString(System.Globalization.CultureInfo.InvariantCulture)
            ? instance
            : null;

    private static PreviewSessionFeature Session(HttpContext context) =>
        context.Features.GetRequiredFeature<PreviewSessionFeature>();

    private static AppFiles Files(HttpContext context) => new(Session(context).Folder);

    private static bool MayStart(AppFiles files, int partyId) =>
        MockUser.MayStart(files.ApplicationMetadata()?["partyTypesAllowed"], partyId);
}

/// <summary>The form data changes the frontend saves, as JSON Patches of each data element.</summary>
internal sealed record MultiPatchRequest(
    IReadOnlyList<PatchListItem> Patches,
    IReadOnlyList<string>? IgnoredValidators
);

internal sealed record PatchListItem(Guid DataElementId, JsonPatch Patch);

internal sealed record MultiPatchResponse(
    IReadOnlyList<object> ValidationIssues,
    IReadOnlyList<DataModelPair> NewDataModels,
    Instance Instance
);

internal sealed record DataModelPair(Guid DataElementId, JsonNode? Data);
