namespace Altinn.App.Analyzers;

public static class Diagnostics
{
    public static readonly DiagnosticDescriptor UnknownError = Warning(
        "ALTINNAPP9999",
        Category.General,
        "Unknown analyzer error",
        "Unknown error occurred during analysis, contact support: '{0}' {1}"
    );

    public static readonly DiagnosticDescriptor ProjectNotFound = Warning(
        "ALTINNAPP0001",
        Category.General,
        "Altinn app project not found",
        "While starting analysis, we couldn't find the project directory - contact support"
    );

    public static class CodeSmells
    {
        public static readonly DiagnosticDescriptor HttpContextAccessorUsage = Warning(
            "ALTINNAPP0500",
            Category.CodeSmells,
            "HttpContextAccessor dangerous usage",
            "IHttpContextAccessor.HttpContext should not be accessed in a constructor, see guidance at: https://learn.microsoft.com/en-us/aspnet/core/fundamentals/use-http-context?view=aspnetcore-8.0#httpcontext-isnt-thread-safe"
        );

        // '{0}' is "Method 'Name'", "Local function 'Name'" or "This lambda".
        public static readonly DiagnosticDescriptor AsyncVoid = Error(
            "ALTINNAPP0502",
            Category.CodeSmells,
            "Async method returns void",
            "{0} is async but returns void. Nothing can await it, so the caller carries on before it finishes, and an "
                + "exception it throws cannot be caught and stops the app. Return Task instead, and await it."
        );
    }

    public static class FormDataWrapperGenerator
    {
        public static readonly DiagnosticDescriptor AppMetadataError = Warning(
            "ALTINNAPP0002",
            Category.Metadata,
            "Application metadata error",
            "Error in applicationmetadata.json: {0}"
        );

        // '{0}' is the property, '{1}' says why the generator cannot read it.
        public static readonly DiagnosticDescriptor ModelNotSupported = Warning(
            "ALTINNAPP0003",
            Category.Metadata,
            "Property is not supported by the generated form data wrapper",
            "Property {0} is not supported by the generated form data wrapper, and paths into it throw "
                + "NotSupportedException: {1}"
        );

        // '{0}' is the model's class, '{1}' the exception's type and message.
        public static readonly DiagnosticDescriptor GeneratorFailed = Warning(
            "ALTINNAPP0004",
            Category.Metadata,
            "Form data wrapper generator failed for a data model",
            "No form data wrapper is generated for {0}, because the generator failed with {1}. The app reads and "
                + "writes its data through reflection, which is slower. This is a bug in the app libraries, contact "
                + "support."
        );
    }

    public static class Contracts
    {
        public static readonly DiagnosticDescriptor IncompleteBuilderDiscarded = Error(
            "ALTINNAPP0701",
            Category.Contracts,
            "Incomplete registration discarded",
            "The result of '{0}' is discarded, but '{1}' is not a usable registration on its own. {2}."
        );

        // '{0}' is the method, '{1}' the interface member, both as Type.Name(parameter types); '{2}' says to declare
        // the member's signature, and to list the interface when the type only inherits it from a base class.
        // Reported once the whole compilation is analyzed, since a call that makes the method a helper can be
        // anywhere in it.
        public static readonly DiagnosticDescriptor ProcessTaskMemberNotImplemented = Error(
            "ALTINNAPP0704",
            Category.Contracts,
            "Process task method does not implement the member it is named after",
            "'{0}' does not implement '{1}', so the runtime never calls it and runs the default implementation "
                + "instead. {2}.",
            WellKnownDiagnosticTags.CompilationEnd
        );
    }

    public static class Authorization
    {
        public static readonly DiagnosticDescriptor MissingServiceOwnerGrant = Error(
            "ALTINNAPP0800",
            Category.Authorization,
            "Service owner is missing required authorization",
            "policy.xml does not permit the app owner '{0}' any of the action(s) [{1}] on {0}/{2}, which is "
                + "required because the app {3} as the service owner. Grant the action(s) to the org subject in "
                + "config/authorization/policy.xml, or run the v8 to v9 upgrade to have a rule inserted."
        );

        public static readonly DiagnosticDescriptor ServiceOwnerGrantNotVerifiable = Warning(
            "ALTINNAPP0801",
            Category.Authorization,
            "Service owner authorization could not be verified",
            "Could not verify that the app owner '{0}' is permitted the action(s) [{1}] on {0}/{2}: {3}. Verify "
                + "this manually - the app performs the corresponding operations as the service owner."
        );

        public static readonly DiagnosticDescriptor PdfShowsRestrictedData = Warning(
            "ALTINNAPP0802",
            Category.Authorization,
            "PDF shows data that needs an action to read",
            "{0} in 'ui/{1}/layouts/{2}.json' shows data from '{3}', which needs the action '{4}' to read, in the "
                + "PDF that '{5}' creates. The PDF is stored as 'ref-data-as-pdf', which {6}, so everyone who can "
                + "read the instance's PDFs sees the data. Set actionRequiredToRead to '{4}' on 'ref-data-as-pdf' "
                + "in applicationmetadata.json, or leave the data out of the PDF."
        );

        public static readonly DiagnosticDescriptor PdfUsesAuthContext = Warning(
            "ALTINNAPP0803",
            Category.Authorization,
            "PDF uses authContext",
            "{0} in '{1}' uses [\"authContext\", \"{2}\"] in the PDF that '{3}' creates. The "
                + "app creates PDFs as the service owner, so the expression gives the service owner's answer, not "
                + "the answer for the user who moved the process on. Base it on the form data or the process "
                + "instead, or leave it out of the PDF."
        );

        public static readonly DiagnosticDescriptor ReadHookRequiresUser = Warning(
            "ALTINNAPP0804",
            Category.Authorization,
            "Code that runs for every reader requires a user",
            "{0} {1}, which fails when the caller is not a user. The app runs {0} for everyone who reads the "
                + "form, the service owner included, and creates PDFs as the service owner, so creating the PDF "
                + "fails if this code runs then. Check the caller first, for example with "
                + "'authenticationContext.Current is Authenticated.User user'."
        );

        // '{0}' is the member that reads, as Type.Member; '{1}' what it does, such as "reads HttpContext.User";
        // '{2}' the entry point it runs for, as Interface.Member, or "a process stage".
        public static readonly DiagnosticDescriptor CallbackReadsHttpContextUser = Error(
            "ALTINNAPP0805",
            Category.Authorization,
            "Code that runs in a workflow callback reads the user from the HTTP context",
            "'{0}' {1}, and v9 runs it in a workflow-engine callback for {2}. That HTTP context is the workflow "
                + "engine's request, with no user and no user token, so the read finds none or fails. Inject "
                + "IAuthenticationContext and read Current instead: in a callback it is Authenticated.App, whose "
                + "OnBehalfOf says who started the work."
        );

        // '{0}' is the member, as Type.Member; '{1}' what it does, such as "tests whether the caller is
        // Authenticated.User" or "casts the caller to Authenticated.SystemUser"; '{2}' the entry point it runs for, as
        // Interface.Member, or "a process stage".
        public static readonly DiagnosticDescriptor CallbackExpectsOtherCaller = Error(
            "ALTINNAPP0806",
            Category.Authorization,
            "Code that runs in a workflow callback expects a caller other than the app",
            "'{0}' {1}, and v9 runs it in a workflow-engine callback for {2}, where IAuthenticationContext.Current is "
                + "always Authenticated.App. Handle Authenticated.App, whose OnBehalfOf says who started the work, such "
                + "as InitiatingClient.User or InitiatingClient.SystemUser."
        );

        // '{0}' is the member that reads, as Type.Member; '{1}' what it does, such as "reads HttpContext.User".
        public static readonly DiagnosticDescriptor ReadsHttpContextUser = Warning(
            "ALTINNAPP0807",
            Category.Authorization,
            "Code reads the user from the HTTP context",
            "'{0}' {1}. Inject IAuthenticationContext and read Current instead: v9 runs some app code in a "
                + "workflow-engine callback, where the HTTP context holds no user."
        );
    }

    public static class Validation
    {
        // '{0}' is the property the initializer sets, '{1}' the property that locates it and is missing, and '{2}' why
        // it is needed. Close to the runtime check in ValidationService.EnsureIssuesReferenceDataElements. A warning,
        // since the missing property can be set in ways the analyzer does not follow.
        public static readonly DiagnosticDescriptor IncompleteIssueLocation = Warning(
            "ALTINNAPP1100",
            Category.Validation,
            "ValidationIssue sets Field without DataElementId or RowIndexes without ComponentId",
            "This ValidationIssue sets {0} but not {1}. Validation fails at runtime without it, since {2}. Set {1}."
        );
    }

    internal static class Metadata
    {
        // Close to the runtime backstop in DataHelper.GetDataFieldValues, so an author who meets one of
        // them after the other reads one explanation rather than two. Deliberately scoped to entries
        // sharing a data type - see MetadataFieldUtils for why the cross-data-type case is left alone.
        public static readonly DiagnosticDescriptor DuplicateFieldId = Error(
            "ALTINNAPP0900",
            Category.Metadata,
            "Duplicate field id in applicationmetadata.json",
            "'{0}' declares the id '{1}' twice for dataTypeId '{2}', on '{3}' and on '{4}'. The id is the key "
                + "the value is stored under on the instance, and the entries for one data type are computed "
                + "together into a map that cannot hold the same key twice - so the app fails instead of "
                + "computing either of them. Give each entry its own id."
        );

        public static readonly DiagnosticDescriptor UnknownFieldDataType = Error(
            "ALTINNAPP0901",
            Category.Metadata,
            "Field references an unknown data type",
            "'{0}' entry '{1}' names the dataTypeId '{2}', which no entry in 'dataTypes' declares. Nothing "
                + "computes it, so its value never reaches the instance. Point it at one of the app's data types, "
                + "or remove the entry."
        );

        public static readonly DiagnosticDescriptor AutoDeleteWithDeletionPrevention = Error(
            "ALTINNAPP0902",
            Category.Metadata,
            "autoDeleteOnProcessEnd combined with preventInstanceDeletionForDays",
            "'autoDeleteOnProcessEnd' deletes the instance when its process ends, but "
                + "'preventInstanceDeletionForDays' forbids deleting it for {0} days after it is archived, which "
                + "also happens when the process ends. The app cannot do both. Remove one of the two settings."
        );
    }

    internal static class Process
    {
        // Worded like the runtime backstop in PdfServiceTask, so an author who meets one of them after the
        // other reads one explanation rather than two. Without it, a PDF service task that cannot be rendered
        // fails only when an instance reaches it.
        public static readonly DiagnosticDescriptor PdfServiceTaskHasNothingToRender = Error(
            "ALTINNAPP1000",
            Category.Process,
            "PDF service task has nothing to render",
            "PDF service task '{0}' has nothing to render, so generating its PDF will fail. List the tasks to "
                + "include in <altinn:pdfConfig><altinn:autoPdfTaskIds>, or set pdfLayoutName in "
                + "'ui/{0}/Settings.json' to design the PDF yourself."
        );

        // The automatic PDF renders each listed task from that task's own UI folder, and the frontend leaves out every
        // other entry: a blank one, the PDF task itself, whose folder holds what people see while the process is at
        // the task, and a task without a UI folder. '{1}' names the entry and '{2}' says why it adds nothing.
        public static readonly DiagnosticDescriptor PdfServiceTaskIncludesEntryThatAddsNothing = Warning(
            "ALTINNAPP1002",
            Category.Process,
            "PDF service task lists an entry that adds nothing to its PDF",
            "PDF service task '{0}' lists {1} in <altinn:autoPdfTaskIds>, which adds nothing to the PDF: {2}. Remove "
                + "the entry, or correct the task id."
        );

        // Worded like the runtime backstop in PdfServiceTask. Without it the frontend finds no layout to render,
        // and the PDF generator times out on every attempt.
        public static readonly DiagnosticDescriptor PdfServiceTaskPdfLayoutNotFound = Error(
            "ALTINNAPP1026",
            Category.Process,
            "PDF service task's pdfLayoutName names a layout that does not exist",
            "PDF service task '{0}' sets pdfLayoutName '{1}' in 'ui/{0}/Settings.json', but there is no layout "
                + "'ui/{0}/layouts/{1}.json', so generating its PDF will fail. Correct pdfLayoutName, or add the "
                + "layout."
        );

        // Worded like the runtime backstop in ProcessTaskConfigurationValidationService, which also covers the
        // types this rule cannot see: those from packages, and a Type that is not a constant. Reported once the
        // whole compilation is analyzed, since a task's type can be declared by any class in it.
        public static readonly DiagnosticDescriptor TaskUsesWrongElement = Error(
            "ALTINNAPP1003",
            Category.Process,
            "Task uses the wrong BPMN element",
            "Task '{0}' declares <altinn:taskType>{1}</altinn:taskType>, which is {2}, but is a <{3}> element. "
                + "Change it to a <{4}> element.",
            WellKnownDiagnosticTags.CompilationEnd
        );

        // The flow rules below have no runtime backstop at startup: a broken flow surfaces as a ProcessException,
        // or worse, only when an instance tries to leave the element in question. ProcessFlowUtils documents the
        // model they share: which nodes and flows they check, and the two rules (ALTINNAPP1005 for an unlisted flow,
        // and ALTINNAPP1009) that go beyond what fails at runtime.
        // '{0}' names the flow, and '{1}' completes the sentence with what is wrong, such as "has no targetRef".
        public static readonly DiagnosticDescriptor SequenceFlowLeadsToUnsupportedElement = Error(
            "ALTINNAPP1004",
            Category.Process,
            "Sequence flow leads to an element the app cannot move to",
            "{0} {1}. An instance can move only to the tasks, service tasks, exclusive gateways and end events of "
                + "the process. Point the flow at one of them, or remove it."
        );

        // '{1}' completes the sentence with the discrepancy, naming the flow.
        public static readonly DiagnosticDescriptor GatewayOutgoingMismatch = Error(
            "ALTINNAPP1005",
            Category.Process,
            "Exclusive gateway's outgoing list does not match its sequence flows",
            "Exclusive gateway '{0}' {1}. The app leaves a gateway only through the sequence flows it lists in "
                + "<bpmn:outgoing>, so every flow that starts at the gateway must be listed, and every listed flow "
                + "must start there. List exactly those flows in <bpmn:outgoing>."
        );

        // Only a warning: a default the app cannot find is ignored, which fails only when the gateway's other
        // flows do not narrow the choice to one.
        public static readonly DiagnosticDescriptor GatewayDefaultNotOutgoing = Warning(
            "ALTINNAPP1006",
            Category.Process,
            "Exclusive gateway's default is not one of the flows it lists",
            "Exclusive gateway '{0}' has default '{1}', which is not a sequence flow it lists in <bpmn:outgoing>, "
                + "so the app ignores the default. Set default to one of the listed flows, or remove it."
        );

        public static readonly DiagnosticDescriptor ElementHasSeveralOutgoingFlows = Error(
            "ALTINNAPP1007",
            Category.Process,
            "Element has more than one outgoing sequence flow",
            "{0} '{1}' has {2} outgoing sequence flows ({3}), so the app cannot tell which one to follow and "
                + "fails when an instance leaves it. Route the flows through an exclusive gateway."
        );

        public static readonly DiagnosticDescriptor ElementHasNoOutgoingFlow = Error(
            "ALTINNAPP1008",
            Category.Process,
            "Element has no outgoing sequence flow",
            "{0} '{1}' has no outgoing sequence flow, so an instance that reaches it can never move on. Connect it "
                + "to the next element of the process."
        );

        // '{1}' counts the nodes and sequence flows with the id; see ProcessFlowUtils for why they share one count.
        public static readonly DiagnosticDescriptor DuplicateProcessElementId = Error(
            "ALTINNAPP1009",
            Category.Process,
            "Duplicate element id in the process",
            "The id '{0}' is used by {1} elements of the process. Give each element its own id."
        );

        // A condition on one listed flow makes the app evaluate every listed flow but the default with
        // ExpressionsExclusiveGateway, which counts a flow without a condition as a match, and more than one match
        // fails. The default is taken only when nothing else matches, so it is the one flow that needs no condition.
        // '{1}' lists the other flows without a condition, '{2}' completes the sentence with when that fails (one
        // such flow fails only alongside a condition that holds, two or more always match together), and '{3}' is
        // the fix.
        public static readonly DiagnosticDescriptor GatewayMixesConditions = Error(
            "ALTINNAPP1010",
            Category.Process,
            "Exclusive gateway mixes flows with and without a condition",
            "Exclusive gateway '{0}' has a condition on some outgoing sequence flows, but none on {1}. Only the "
                + "gateway's default may leave out the condition: the app treats any other flow without one as always "
                + "true, {2}. {3}."
        );

        // Only a warning: the conditions on the flows may keep every instance out of the loop. '{1}' completes the
        // sentence with the other gateways in the loop.
        public static readonly DiagnosticDescriptor GatewayLoop = Warning(
            "ALTINNAPP1011",
            Category.Process,
            "Exclusive gateways form a loop",
            "Exclusive gateway '{0}' {1}, with no task in between. An instance that follows the loop makes the app "
                + "recurse until the process crashes. Put a task in the loop, or remove one of its sequence flows."
        );

        // ExpressionsExclusiveGateway evaluates every listed flow but the default, and parsing an empty condition
        // throws (GetExpressionFromCondition), so the gateway fails whatever the instance data. '{1}' names the flow.
        // An empty condition on the default is ALTINNAPP1023.
        public static readonly DiagnosticDescriptor GatewayEmptyCondition = Error(
            "ALTINNAPP1012",
            Category.Process,
            "Exclusive gateway lists a flow with an empty condition",
            "Exclusive gateway '{0}' lists {1}, which has an empty condition, so the app fails every time an instance "
                + "leaves the gateway. Give the flow a condition, or remove the empty <bpmn:conditionExpression>."
        );

        // Only for references whose failure is certain: an unknown id fails startup, the sign or payment action, or
        // the task when an instance reaches it. The others are ALTINNAPP1018 and ALTINNAPP1019.
        // '{1}' is the quoted id, or says that it is empty.
        public static readonly DiagnosticDescriptor UnknownDataType = Error(
            "ALTINNAPP1013",
            Category.Process,
            "Process references an unknown data type",
            "Task '{0}' names {1} in {2}, but no entry in 'dataTypes' in applicationmetadata.json has that id, so the "
                + "app fails where it uses it. Correct the id, or add the data type."
        );

        // Nothing creates the data type, and nothing checks for it at startup: the PDF is generated and then fails
        // to be stored, whenever the task generates one. '{2}' says when that is.
        public static readonly DiagnosticDescriptor PdfDataTypeMissing = Error(
            "ALTINNAPP1014",
            Category.Process,
            "PDF service task has no data type to store its PDFs in",
            "Task '{0}' of type '{1}' stores the PDFs it generates in the data type 'ref-data-as-pdf', but no entry "
                + "in 'dataTypes' in applicationmetadata.json has that id, so storing them fails {2}. Add a data type "
                + "'ref-data-as-pdf' with allowedContentTypes [\"application/pdf\"]."
        );

        // '{3}' says what is wrong with the data type and what happens, '{4}' how to fix it.
        public static readonly DiagnosticDescriptor DataTypeCannotHoldTaskData = Error(
            "ALTINNAPP1015",
            Category.Process,
            "Data type cannot hold what the task stores in it",
            "Task '{0}' stores {1} in the data type '{2}', but {3}. {4}."
        );

        // An error, although only the Development startup check (AllowedContributorsHelper) fails on it: in every
        // other environment the app runs, and nothing else keeps signatures and payment information from being
        // changed. Who else may write depends on the list (AllowedContributorsHelper.IsValidContributor): anyone
        // when it is empty, the service owners it names otherwise. '{3}' is what follows, which includes the startup
        // check only in a task that has one.
        public static readonly DiagnosticDescriptor DataTypeNotAppOwned = Error(
            "ALTINNAPP1016",
            Category.Process,
            "Data type must be app-owned",
            "Task '{0}' keeps {1} in the data type '{2}', whose effective contributor list is not exactly [\"app:owned\"]. "
                + "{3} Set allowedContributors to [\"app:owned\"]. "
                + "Remove any non-empty legacy allowedContributers field, or set it to [\"app:owned\"] too."
        );

        // A warning, since keeping a data type for a task that was removed is legitimate: old instances still hold
        // its data. '{1}' is the quoted task id or null, '{2}' says why it is not a task, and '{3}' what follows.
        public static readonly DiagnosticDescriptor DataTypeTaskNotFound = Warning(
            "ALTINNAPP1017",
            Category.Process,
            "Data type belongs to a task that does not exist",
            "Data type '{0}' has {1} in its taskIds, but {2}. The process never stops there, so {3}. Correct the "
                + "entry, or remove it from taskIds."
        );

        // A warning, since nothing fails: the runtime filters by these ids, so one that matches nothing is skipped.
        // '{1}' is the quoted id, '{3}' says what the app skips, '{4}' how to fix it.
        public static readonly DiagnosticDescriptor DataTypeIgnored = Warning(
            "ALTINNAPP1018",
            Category.Process,
            "Process references a data type that the app skips",
            "Task '{0}' names {1} in {2}, but {3}. {4}."
        );

        // A warning, since the connected data type matters only to conditions that read the data model without
        // naming a data type (ExpressionsExclusiveGateway), and to the app's own gateway for that id.
        public static readonly DiagnosticDescriptor GatewayUnknownDataType = Warning(
            "ALTINNAPP1019",
            Category.Process,
            "Exclusive gateway references an unknown data type",
            "Exclusive gateway '{0}' names {1} in <altinn:connectedDataTypeId>, but no entry in 'dataTypes' in "
                + "applicationmetadata.json has that id. The gateway's conditions then find no data element, so a "
                + "condition that reads [\"dataModel\", ...] without naming a data type fails when an instance "
                + "leaves the gateway. Correct the id, or add the data type."
        );

        // Only for settings without which the built-in task type fails for certain: at startup, or every time the task
        // runs. Startup checks the signing settings for null only, and an empty element reads as an empty string, which
        // passes; settings that differ by environment it checks only for the environment the app runs in. Also for a
        // value the app cannot read as the type it expects, which fails loading the process or the task's startup
        // check. '{1}' says what is missing or invalid, and where; '{2}' what happens; '{3}' how to fix it.
        public static readonly DiagnosticDescriptor TaskSettingInvalid = Error(
            "ALTINNAPP1020",
            Category.Process,
            "Task configuration is missing a required setting or has an invalid value",
            "Task '{0}' {1}, so {2}. {3}."
        );

        // A warning, since nothing fails where the element is: the runtime deserializes the process with
        // XmlSerializer, which skips what it does not read, so the setting is lost without a word. Elements with
        // other names in other namespaces belong to other tools and are left alone. '{1}' is the element, '{2}' its
        // parent, '{3}' why the app ignores it, '{4}' how to fix it.
        public static readonly DiagnosticDescriptor TaskConfigurationElementIgnored = Warning(
            "ALTINNAPP1021",
            Category.Process,
            "Task configuration contains an element the app ignores",
            "Task '{0}' has {1} in {2}, which {3}. {4}."
        );

        // For an env attribute that does not do what it says: a name the app does not recognize, which applies in
        // none of the environments, and an attribute the app does not read, because of its case or namespace prefix or
        // because the element takes none, which applies in every one. A warning, since the entry may be meant for an
        // environment name the app does not recognize either: the runtime maps every such name to the same unknown
        // environment. '{1}' is the attribute, '{2}' the element it is on, '{3}' what the app makes of it, '{4}' how
        // to fix it.
        public static readonly DiagnosticDescriptor UnusableEnvironmentAttribute = Warning(
            "ALTINNAPP1022",
            Category.Process,
            "Task configuration has an env attribute the app cannot use",
            "Task '{0}' has {1} on {2}, {3}. {4}."
        );

        // The app runs the same check at startup (SubformPdfServiceTask.ValidateConfiguration). '{2}' is what is
        // wrong with the folder, '{3}' how to fix it.
        public static readonly DiagnosticDescriptor SubformPdfUiFolderCannotRender = Error(
            "ALTINNAPP1024",
            Category.Process,
            "Subform PDF service task names a UI folder it cannot render",
            "Subform PDF service task '{0}' renders the subform UI folder '{1}' named in "
                + "<altinn:subformPdfConfig><altinn:subformUiFolder>, but {2}, so the app does not start. {3}."
        );

        // A gateway after a service task gets the action the service task ends with
        // (ProcessNextContinuation), not the user's, and a failed service task can only be resumed, not left through
        // process/next with an action. The types this rule names never end with one; fiksArkiv and an app's own
        // service task types may. '{1}' names the conditions that read the action, and '{3}' is the task's type.
        public static readonly DiagnosticDescriptor GatewayActionAfterServiceTask = Error(
            "ALTINNAPP1030",
            Category.Process,
            "Exclusive gateway routes on gatewayAction right after a service task that returns no action",
            "Exclusive gateway '{0}' reads [\"gatewayAction\"] in {1}, but directly follows service task '{2}'. A "
                + "gateway after a service task sees the action the service task returns, and a '{3}' task returns "
                + "none, so [\"gatewayAction\"] is always null there: not the action of the task before, and not "
                + "'reject', since a failed service task can only be retried. Move service task '{2}' after the "
                + "gateway, onto the branch that needs it, or remove the gateway if it only takes the user back from "
                + "a failed service task."
        );

        // The app never evaluates the default's condition, and also fails to start on one, so a condition that
        // seems to work in a test does not decide anything.
        public static readonly DiagnosticDescriptor GatewayDefaultHasCondition = Error(
            "ALTINNAPP1023",
            Category.Process,
            "Exclusive gateway's default flow has a condition",
            "Exclusive gateway '{0}' has a condition on its default, sequence flow '{1}'. The gateway takes its "
                + "default only when no other flow's condition holds, and never evaluates the default's own "
                + "condition, so the app does not start. Remove the <bpmn:conditionExpression> from '{1}', or remove "
                + "default=\"{1}\" from the gateway so the condition is evaluated."
        );

        // Validation is what keeps an unsigned instance in a signing task. The analyzer cannot see whether a validator
        // of the app's own requires the signatures, which is what <NoWarn> is for: it silences an analyzer's error
        // too. A severity in .editorconfig does not, since the diagnostic is in process.bpmn and not in a source
        // file. '{1}' says what does not apply, '{2}' how to fix it.
        public static readonly DiagnosticDescriptor SigningTaskRequiresNoSignature = Error(
            "ALTINNAPP1031",
            Category.Process,
            "Signing task can be completed without a signature",
            "Signing task '{0}' requires no signature: {1}. An instance can then leave the task unsigned. {2}. "
                + "Add ALTINNAPP1031 to <NoWarn> in the project file only if a validator of the app's own requires "
                + "the signatures of every signing task."
        );

        // The required actions restrict reading as well as writing, where ALTINNAPP1016 is about writing only. '{1}'
        // is what the task keeps, and '{3}' what the data type lacks.
        public static readonly DiagnosticDescriptor SigningDataTypeNotRestricted = Error(
            "ALTINNAPP1032",
            Category.Process,
            "Signing data type must require an action to read and write",
            "Task '{0}' keeps {1} in the data type '{2}', which has {3}. Only a data type that requires an action "
                + "to read and to write keeps that data to the app. Set actionRequiredToRead and "
                + "actionRequiredToWrite on the data type to an action, such as 'signature-access', and grant that "
                + "action to the service owner only in config/authorization/policy.xml. The app reads and writes "
                + "the data as the service owner. The data holds national identity numbers. If users are to read "
                + "it, set actionRequiredToRead to another action and grant that one to them and the service owner."
        );

        // Shadow fields are data to remove when the task ends (CommonTaskFinalization), and data the task has signed
        // must stay as it was signed.
        public static readonly DiagnosticDescriptor SignedFormDataHasShadowFields = Error(
            "ALTINNAPP1033",
            Category.Process,
            "Task signs its own form data, which has shadow fields",
            "Task '{0}' signs the data type '{1}', which is a data model bound to the task and has "
                + "appLogic.shadowFields. The task cannot remove shadow fields from data it has signed without "
                + "breaking the signature. Remove the shadow fields and appLogic.shadowFields from the data type, and "
                + "keep throwaway data in a separate data model that the task does not sign."
        );
    }

    internal static class Deprecations
    {
        public static readonly DiagnosticDescriptor EnablePdfCreation = Error(
            "ALTINNAPP0600",
            Category.Deprecation,
            "enablePdfCreation is not supported",
            "'enablePdfCreation' on dataType '{0}' is no longer supported by this version of the app backend. Generate PDFs with a PDF service task instead."
        );

        public static readonly DiagnosticDescriptor LegacyEFormidling = Error(
            "ALTINNAPP0601",
            Category.Deprecation,
            "Legacy eFormidling configuration is not supported",
            "The 'eFormidling' configuration block in applicationmetadata.json is no longer supported. Configure eFormidling on a BPMN eFormidling service task instead."
        );

        // Reported instead of an ignored element and a missing subformUiFolder (ALTINNAPP1020), so the app developer
        // learns what to change. '{1}' is the old setting.
        public static readonly DiagnosticDescriptor SubformPdfComponentSettings = Error(
            "ALTINNAPP0602",
            Category.Deprecation,
            "subformComponentId and subformDataTypeId are not supported",
            "Task '{0}' has <altinn:{1}> in <altinn:subformPdfConfig>, which is no longer supported by this version of "
                + "the app backend. Name the subform's UI folder in <altinn:subformUiFolder> instead: the app renders "
                + "the entries from that folder and takes their data type from its defaultDataType. "
                + "'studioctl app upgrade v9' makes this change."
        );

        // An error, since the app would otherwise run with the data type bound to no task, which nothing else
        // reports.
        public static readonly DiagnosticDescriptor TaskId = Error(
            "ALTINNAPP0603",
            Category.Deprecation,
            "taskId is not supported",
            "'taskId' on dataType '{0}' is no longer supported by this version of the app backend, so the data type is bound to no task: it is not auto-created or validated in '{1}', and users can change its data in every task. Replace it with \"taskIds\": [\"{1}\"]; studioctl app upgrade v9 does this."
        );

        // A warning, since the app works as taskIds says, whatever task the taskId names.
        public static readonly DiagnosticDescriptor TaskIdNextToTaskIds = Warning(
            "ALTINNAPP0604",
            Category.Deprecation,
            "taskId next to taskIds is ignored",
            "'taskId' on dataType '{0}' is no longer supported by this version of the app backend and is ignored, so the data type is bound only to the tasks in its taskIds. Remove the taskId '{1}', and list every task the data belongs to in taskIds."
        );
    }

    private const string DocsRoot =
        "https://docs.altinn.studio/nb/altinn-studio/v9/develop-a-service/reference/analysis/";
    private const string RulesRoot = DocsRoot + "rules/";

    private static DiagnosticDescriptor Warning(string id, string category, string title, string messageFormat) =>
        Create(id, title, messageFormat, category, DiagnosticSeverity.Warning);

    private static DiagnosticDescriptor Error(
        string id,
        string category,
        string title,
        string messageFormat,
        params string[] customTags
    ) => Create(id, title, messageFormat, category, DiagnosticSeverity.Error, customTags);

    private static DiagnosticDescriptor Create(
        string id,
        string title,
        string messageFormat,
        string category,
        DiagnosticSeverity severity,
        params string[] customTags
    ) =>
        new(
            id,
            title,
            messageFormat,
            category,
            severity,
            true,
            helpLinkUri: RulesRoot + id.ToLowerInvariant(),
            customTags: customTags
        );

    private static class Category
    {
        public const string General = nameof(General);
        public const string Metadata = nameof(Metadata);
        public const string CodeSmells = nameof(CodeSmells);
        public const string Deprecation = nameof(Deprecation);
        public const string Contracts = nameof(Contracts);
        public const string Authorization = nameof(Authorization);
        public const string Process = nameof(Process);
        public const string Validation = nameof(Validation);
    }
}
