using Altinn.Studio.Cli.Upgrade.Forms;
using static Altinn.Studio.Cli.Upgrade.Forms.ApiUses;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9;

/// <summary>
/// The APIs of the process that v9 removed. v9 runs the process in the workflow engine, and the code that ran in a
/// task or at the end of the process moves to the lifecycle handlers of <c>Altinn.App.Core.Features.Process</c>. What
/// they do differs from what the v8 interfaces did, so a person moves the code.
/// </summary>
internal static class RemovedProcessApis
{
    private const string PdfGuide = "https://docs.altinn.studio/nb/altinn-studio/v8/guides/development/pdf";

    private static readonly IReadOnlySet<string> _taskEvents = Names(
        "IProcessTaskStart",
        "IProcessTaskEnd",
        "IProcessTaskAbandon",
        "ITaskEvents"
    );
    private static readonly IReadOnlySet<string> _processEnd = Names("IProcessEnd");
    private static readonly IReadOnlySet<string> _pdfFormatter = Names("IPdfFormatter", "NullPdfFormatter");
    private static readonly IReadOnlySet<string> _eventReceiver = Names(
        "IEventHandler",
        "IEventHandlerResolver",
        "IEventSecretCodeProvider",
        "KeyVaultEventSecretCodeProvider",
        "IEventsSubscription",
        "EventsSubscriptionClient",
        "SubscriptionValidationHandler",
        "UnhandledEventHandler",
        "EventsReceiverController"
    );
    private static readonly IReadOnlySet<string> _internalHandlers = Names(
        "IProcessEventDispatcher",
        "IProcessEventHandlerDelegator",
        "IProcessTaskInitializer",
        "IProcessTaskFinalizer",
        "IStartTaskEventHandler",
        "IEndTaskEventHandler",
        "IAbandonTaskEventHandler",
        "IEndEventEventHandler",
        "ProcessEventDispatcher",
        "ProcessEventHandlingDelegator",
        "ProcessTaskInitializer",
        "StartTaskEventHandler",
        "EndTaskEventHandler",
        "AbandonTaskEventHandler",
        "EndEventEventHandler"
    );
    private static readonly IReadOnlySet<string> _dataLockers = Names(
        "IProcessTaskDataLocker",
        "ProcessTaskDataLocker"
    );

    public static readonly RemovedApi TaskEvents = new(
        "v9.api.portTaskEvents",
        "Removed process task event interfaces (IProcessTaskStart/IProcessTaskEnd/IProcessTaskAbandon/ITaskEvents) "
            + "are used by this app and must be ported by hand. Replace them with the task lifecycle handlers in "
            + "Altinn.App.Core.Features.Process (IOnTaskStartingHandler/IOnTaskEndingHandler/IOnTaskAbandoningHandler): "
            + "split the logic into ShouldRunForTask(taskId) and Execute(context); read and write instance data via "
            + "context.InstanceDataMutator (the Instance object and prefill dictionary are no longer passed in); return "
            + "a HandlerResult (Success/FailedRetryable/FailedPermanent); and make handlers idempotent, as the workflow "
            + "engine may retry them. Remember to update the matching DI registrations. Usages found:",
        file => Types(file.Root, _taskEvents)
    );

    public static readonly RemovedApi ProcessEnd = new(
        "v9.api.portProcessEnd",
        "The removed IProcessEnd interface is used by this app and must be ported by hand. Replace it with "
            + "IOnProcessEndedHandler in Altinn.App.Core.Features.Process, which runs after the ended process is saved, "
            + "however the process ended. Move the logic into Execute(context); read and "
            + "write instance data via context.InstanceDataMutator instead of IDataClient/IInstanceClient (the Instance "
            + "object and events list are no longer passed in, and there is no HttpContext); return a HandlerResult "
            + "(Success/FailedRetryable/FailedPermanent); "
            + "and make the handler idempotent, as the workflow engine may retry it. "
            + "Remember to update the matching DI registration. Usages found:",
        file => Types(file.Root, _processEnd)
    );

    private static readonly IReadOnlySet<string> _appEvents = Names("IAppEvents", "DefaultAppEvents");

    /// <summary>v8 called <c>OnEndAppEvent</c> when a process ended, and never <c>OnStartAppEvent</c>.</summary>
    public static readonly RemovedApi AppEvents = new(
        "v9.api.portAppEvents",
        "The removed IAppEvents interface or its DefaultAppEvents implementation is used by this app. Version 9 "
            + "never calls it. Move what OnEndAppEvent does to an IOnProcessEndedHandler "
            + "(Altinn.App.Core.Features.Process). Make it idempotent, and use "
            + "context.InstanceDataMutator instead of IDataClient/IInstanceClient. The handler runs after the ended "
            + "process is saved, so it cannot stop the process from ending. A check that must stop it becomes "
            + "validation on the task before the end event when the user can correct what it finds. Otherwise it "
            + "goes in that task's IOnTaskEndingHandler, or its IOnTaskAbandoningHandler when a rejection ends the "
            + "process. They run on every such exit from the task, also when the process goes on to another task. "
            + "The libraries delete autoDeleteOnProcessEnd data types themselves. Delete OnStartAppEvent, which "
            + "version 8 never called. Usages found:",
        file =>
            file.Semantics is { } semantics
                ? LibraryTypes(file.Root, semantics, _appEvents)
                : Types(file.Root, _appEvents)
    )
    {
        ByMeaning = true,
    };

    /// <summary>
    /// What an <c>IPdfFormatter</c> decided in C# becomes a list of what the PDF leaves out, or a layout of its own.
    /// </summary>
    public static readonly RemovedApi PdfFormatter = new(
        "v9.api.replaceFormatter",
        "IPdfFormatter is removed in v9, so this code no longer compiles. Leave pages or components out of "
            + "the PDF with excludeFromPdf in the task's Settings.json, or, for conditional logic, use a PDF service "
            + $"task with a custom layout (pdfLayoutName, see {PdfGuide}). Then delete the class and its "
            + "DI registration. Usages found:",
        file => Types(file.Root, _pdfFormatter)
    );

    /// <summary>
    /// v9 has no endpoint that receives events, and nothing in its place. Publishing events with <c>IEventsClient</c>
    /// is the same. The models of a subscription have names too common to find, and a file that uses them names
    /// <c>IEventsSubscription</c> too.
    /// </summary>
    public static readonly RemovedApi EventReceiver = new(
        "v9.api.removeEventReceiver",
        "The Altinn Events receive stack is removed in v9 with no replacement: the app no longer exposes "
            + "/api/v1/eventsreceiver, so IEventHandler implementations are never invoked, and "
            + "IEventsSubscription/IEventSecretCodeProvider have nothing to subscribe or validate for. If the app "
            + "subscribed to its own events as a timer (the pattern the eFormidling reminder loop used), move that "
            + "logic into a BPMN service task - the workflow engine can now wait durably and re-poll on its own "
            + "schedule. Inbound events from other systems need an endpoint the app owns (for example a custom "
            + "controller) designed for that purpose. Publishing app events through IEventsClient still works and is "
            + "not affected. Remove these usages and their DI registrations, or port them by hand:",
        file => Types(file.Root, _eventReceiver)
    );

    private static readonly IReadOnlySet<string> _resultTypes = Names(
        "ServiceTaskErrorHandling",
        "ServiceTaskErrorStrategy",
        "ServiceTaskSuccessResult",
        "ServiceTaskFailedResult"
    );
    private static readonly IReadOnlySet<string> _failedFactories = Names(
        "FailedAbortProcessNext",
        "FailedContinueProcessNext"
    );

    // Failed is too common a name to find alone. Without the project, it is found on ServiceTaskResult only.
    private static readonly IReadOnlySet<string> _failed = Names("Failed");

    /// <summary>
    /// Which of a retry, a failure and an end of the task a result in v9 is depends on what the app means, so a
    /// person chooses.
    /// </summary>
    public static readonly RemovedApi ServiceTaskResults = new(
        "v9.api.updateServiceTaskResults",
        "The ServiceTaskResult API changed in v9. The ServiceTaskErrorHandling record and "
            + "ServiceTaskErrorStrategy enum are removed, along with the ServiceTaskSuccessResult and "
            + "ServiceTaskFailedResult types (declare ServiceTaskResult instead) and the Failed(...)/"
            + "FailedAbortProcessNext()/FailedContinueProcessNext(...) factories. Rebuild the result using "
            + "ServiceTaskResult.FailedRetryable(message) (transient failure the engine should retry), "
            + "FailedPermanent(message) (give up), or EndTask(action) (succeed and advance the process). "
            + "For an external outcome that has not arrived yet, use a stage that returns Defer, or an ExternalStage. "
            + "Call sites found:",
        file =>
            ServiceTaskExecute.Left(
                file,
                file.Semantics is { } semantics
                    ? ApiUses
                        .LibraryTypes(file.Root, semantics, _resultTypes)
                        .Concat(LibraryCalls(file.Root, semantics, _failedFactories))
                        .Concat(LibraryCalls(file.Root, semantics, _failed, type: "ServiceTaskResult"))
                    : ApiUses
                        .TypeReferences(file.Root, _resultTypes)
                        .Concat(Calls(file.Root, _failedFactories))
                        .Concat(CallsOn(file.Root, "ServiceTaskResult", _failed))
            )
    )
    {
        ByMeaning = true,
    };

    /// <summary>
    /// The handlers of the process that ran in the app in v8. They were never meant for apps, and v9 runs the process
    /// in the workflow engine.
    /// </summary>
    public static readonly RemovedApi InternalHandlers = new(
        "v9.api.removeInternalHandlers",
        "This app references internal in-process engine handler types that were removed in v9 (the in-process "
            + "process orchestration was replaced by the external workflow engine's command pipeline). These were "
            + "never part of the supported app API and have no drop-in replacement; rework the logic against the "
            + "supported task lifecycle handlers in Altinn.App.Core.Features.Process. References found:",
        file => Types(file.Root, _internalHandlers)
    );

    /// <summary>v8 locked the data of a task when it ended. v9 does not, so nothing takes their place.</summary>
    public static readonly RemovedApi DataLockers = new(
        "v9.api.removeDataLockers",
        "This app references the types that locked a task's data when the task ended and unlocked it when the "
            + "task started. v9 does neither, and nothing replaces the types: the data type's taskIds in "
            + "applicationmetadata.json decide in which tasks its data can change. Remove the code that uses them. "
            + "References found:",
        file => Types(file.Root, _dataLockers)
    );
}
