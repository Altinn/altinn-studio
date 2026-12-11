using System.Text.Json.Nodes;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;
using WorkflowEngine.Core.Utils;
using WorkflowEngine.Models;

// Urls should not be hard-coded
#pragma warning disable S1075

namespace WorkflowEngine.Core.Metadata;

/// <summary>
/// Stable links into the engine's technical guide, used to point Swagger users at the
/// deeper behavioral documentation without duplicating it in operation descriptions.
/// </summary>
internal static class EngineApiDocs
{
    public const string TechnicalGuideUrl =
        "https://github.com/Altinn/altinn-studio/blob/main/src/Runtime/workflow-engine/docs/technical-guide.md";
}

/// <summary>
/// Enriches the generated OpenAPI document with information the built-in generator cannot infer:
/// the valid values for the <c>status</c> query filter (enum-array query params render without an
/// item schema), human-friendly query-parameter descriptions, and per-operation links into the
/// technical guide.
/// </summary>
internal sealed class EngineApiDocsOperationTransformer : IOpenApiOperationTransformer
{
    /// <summary>Per-operation deep links into the technical guide (operationId → heading anchor).</summary>
    private static readonly Dictionary<string, string> _operationDocAnchors = new()
    {
        ["ListNamespaces"] = "api-reference",
        ["EnqueueWorkflows"] = "enqueue-workflows",
        ["ListWorkflows"] = "list-workflows",
        ["GetWorkflow"] = "get-single-workflow",
        ["GetWorkflowDependencyGraph"] = "dependency-graphs",
        ["CancelWorkflow"] = "immediate-vs-distributed-cancellation",
        ["ResumeWorkflow"] = "resume",
        ["ListWorkflowFailureGroups"] = "list-failure-groups",
        ["ResumeFailedWorkflows"] = "resume-failed-workflows",
        ["AbandonWorkflow"] = "abandon",
        ["NudgeWorkflow"] = "nudge",
        ["FailWorkflow"] = "fail",
        ["ListCollections"] = "list-collections",
        ["GetCollection"] = "get-collection",
        ["StreamCollectionEvents"] = "collection-events",
        ["ListNamespaceThrottles"] = "list-namespace-throttles",
        ["GetNamespaceThrottle"] = "get-namespace-throttle",
        ["TripNamespaceThrottle"] = "force-trip-throttle",
        ["ClearNamespaceThrottle"] = "force-clear-throttle",

        ["MintMailbox"] = "mint-mailbox",
        ["GetMailbox"] = "get-mailbox",
        ["CloseMailbox"] = "close-mailbox",
        ["DeliverToMailbox"] = "deliver-to-mailbox",
    };

    private static readonly Dictionary<string, string> _listWorkflowParamDescriptions = new()
    {
        ["status"] =
            "Filter by workflow status (repeatable, case-insensitive). Omit to return all statuses; an unrecognized value returns 400.",
        ["label"] = "Filter by label, formatted as key:value (repeatable). Entries without a colon are ignored.",
        ["collectionKey"] = "Filter to a single workflow collection.",
        ["role"] =
            "Filter by workflow role: 'Primary' matches workflows the process waits on (isHead directive true "
            + "or unset, so it returns rows whose isHead field reads null), 'Auxiliary' matches workflows that "
            + "run beside the process (isHead directive false). Case-insensitive; omit to return both, and an "
            + "unrecognized value returns 400.",
        ["cursor"] = "Pagination cursor — pass the nextCursor from the previous response to fetch the next page.",
        ["pageSize"] = "Items per page (default 25, clamped to 1–100).",
        ["includeState"] =
            "Include the app's own state payloads — initialState and every step's stateOut — in the response "
            + "(default true). A status reader that has no use for them, such as Studio's admin panel, passes false.",
    };

    private static readonly Dictionary<string, string> _listCollectionParamDescriptions = new()
    {
        ["key"] =
            "Annotate mode: report health for these collection keys (repeatable; duplicates are deduplicated). "
            + "Mutually exclusive with cursor and failures (400). Requests with more distinct keys than "
            + "pagination.maxAnnotateKeys (default 100) are rejected with 400, never truncated. Keys without a "
            + "collection row are reported in unmatchedKeys.",
        ["failures"] =
            "Discover mode: only collections containing at least one failed workflow (Failed, Canceled, "
            + "DependencyFailed; Abandoned never matches). 'Primary' restricts to failed primary workflows, "
            + "'Auxiliary' to failed auxiliary workflows, 'Any' takes both roles. Case-insensitive; an "
            + "unrecognized value returns 400.",
        ["cursor"] =
            "Pagination cursor — pass the nextCursor from the previous response to fetch the next page. "
            + "Not valid together with key.",
        ["pageSize"] = "Items per page (default 25, clamped to 1–100). Ignored in annotate (key) mode.",
    };

    private static readonly Dictionary<string, string> _collectionEventsParamDescriptions = new()
    {
        ["until"] =
            "'Settled' ends the stream after the first snapshot in which the collection has a head and every head is "
            + "terminal (Waiting and Held are not). Case-insensitive; an unrecognized value returns 400. Without it, "
            + "only the client, the collection's deletion or the replica's shutdown ends the stream.",
    };

    public Task TransformAsync(
        OpenApiOperation operation,
        OpenApiOperationTransformerContext context,
        CancellationToken cancellationToken
    )
    {
        var operationId = operation.OperationId;
        if (operationId is null)
            return Task.CompletedTask;

        if (_operationDocAnchors.TryGetValue(operationId, out var anchor))
        {
            operation.ExternalDocs = new OpenApiExternalDocs
            {
                Description = "Full behavior in the technical guide",
                Url = new Uri($"{EngineApiDocs.TechnicalGuideUrl}#{anchor}"),
            };
        }

        if (operationId == "ListWorkflows")
            ApplyParameterDocs(
                operation,
                _listWorkflowParamDescriptions,
                new()
                {
                    ["status"] = new OpenApiSchema
                    {
                        Type = JsonSchemaType.Array,
                        Items = EnumSchema<PersistentItemStatus>(),
                    },
                    ["role"] = EnumSchema<WorkflowRole>(),
                }
            );

        if (operationId == "ListCollections")
            ApplyParameterDocs(
                operation,
                _listCollectionParamDescriptions,
                new() { ["failures"] = EnumSchema<CollectionFailureFilter>() }
            );

        if (operationId == "StreamCollectionEvents")
            ApplyParameterDocs(
                operation,
                _collectionEventsParamDescriptions,
                new() { ["until"] = EnumSchema<CollectionEventsUntil>() }
            );

        return Task.CompletedTask;
    }

    /// <summary>
    /// Describes an operation's query parameters and replaces the schema of its name-parsed enum
    /// parameters. Minimal APIs infer a bare string for those, so the schema is set here to list
    /// exactly the names the endpoint accepts.
    /// </summary>
    private static void ApplyParameterDocs(
        OpenApiOperation operation,
        Dictionary<string, string> descriptions,
        Dictionary<string, OpenApiSchema> enumSchemas
    )
    {
        if (operation.Parameters is null)
            return;

        foreach (var parameter in operation.Parameters.OfType<OpenApiParameter>())
        {
            if (parameter.Name is { } name && descriptions.TryGetValue(name, out var description))
                parameter.Description = description;

            if (parameter.Name is { } enumName && enumSchemas.TryGetValue(enumName, out var enumSchema))
                parameter.Schema = enumSchema;
        }
    }

    /// <summary>
    /// A string schema enumerating the declared names of <typeparamref name="TEnum"/> — the same
    /// list <see cref="EnumNames"/> accepts, so the document and the parser cannot disagree.
    /// </summary>
    private static OpenApiSchema EnumSchema<TEnum>()
        where TEnum : struct, Enum =>
        new()
        {
            Type = JsonSchemaType.String,
            Enum = [.. EnumNames.Of<TEnum>().Select(JsonNode (x) => JsonValue.Create(x))],
        };
}

/// <summary>
/// Adds a document-level link to the engine's technical guide, surfaced by Swagger UI near the title.
/// </summary>
internal sealed class EngineApiDocsDocumentTransformer : IOpenApiDocumentTransformer
{
    public Task TransformAsync(
        OpenApiDocument document,
        OpenApiDocumentTransformerContext context,
        CancellationToken cancellationToken
    )
    {
        document.ExternalDocs = new OpenApiExternalDocs
        {
            Description = "Workflow Engine technical guide",
            Url = new Uri(EngineApiDocs.TechnicalGuideUrl),
        };

        return Task.CompletedTask;
    }
}
