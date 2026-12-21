namespace Altinn.App.Core.Features;

partial class Telemetry
{
    // Attribute names for logs written in Altinn.App.Core/Internal.
    internal static partial class InternalLabels
    {
        /// <summary>The .NET type of a data model, as on the serialization spans.</summary>
        internal const string DataModelTypeName = "altinn.data.model.type";

        /// <summary>The code of a validation issue, such as <c>required</c>.</summary>
        internal const string ValidationIssueCode = "altinn.validation.issue.code";

        /// <summary>The ID of a text resource.</summary>
        internal const string TextResourceId = "altinn.text_resource.id";

        /// <summary>The data source of a variable in a text resource, such as <c>dataModel.default</c>.</summary>
        internal const string TextResourceVariableDataSource = "altinn.text_resource.variable.data_source";

        /// <summary>The key of a variable in a text resource, such as a field path in the data model.</summary>
        internal const string TextResourceVariableKey = "altinn.text_resource.variable.key";

        /// <summary>
        /// How a workflow callback step settled a failed Storage read: <c>follows_committed_save</c>,
        /// <c>no_matching_save</c> or <c>lookup_failed</c>.
        /// </summary>
        internal const string ProcessCallbackReadFailureOutcome = "altinn.process.callback.read_failure.outcome";

        /// <summary>The ID of the secret that signed a workflow callback token. Never the secret itself.</summary>
        internal const string ProcessCallbackTokenSecretId = "altinn.process.callback.token.secret_id";

        /// <summary>The <c>jti</c> claim of a workflow callback token.</summary>
        internal const string ProcessCallbackTokenJti = "altinn.process.callback.token.jti";

        /// <summary>The kind of service task verdict an earlier attempt committed, such as <c>completed</c>.</summary>
        internal const string ServiceTaskVerdictCommitted = "altinn.process.service_task.verdict.committed";

        /// <summary>The kind of service task verdict this attempt reached.</summary>
        internal const string ServiceTaskVerdictOwn = "altinn.process.service_task.verdict.own";

        /// <summary>Whether the committed and the own verdict end the task with different actions.</summary>
        internal const string ServiceTaskVerdictActionsDiffer = "altinn.process.service_task.verdict.actions_differ";

        /// <summary>The .NET type that implements a service task.</summary>
        internal const string ServiceTaskImplementation = "altinn.process.service_task.implementation";

        /// <summary>The IDs of the process elements a process next can move to, after gateways are followed.</summary>
        internal const string ProcessNextElements = "altinn.process.next.elements";

        /// <summary>Whether an authorization request was permitted.</summary>
        internal const string AuthorizationAuthorized = "altinn.authorization.authorized";

        /// <summary>The name of an app library interface that apps implement, such as <c>IServiceTask</c>.</summary>
        internal const string AppLibInterface = "altinn.app_lib.interface";

        /// <summary>A value the workflow engine sent that this version of the app libraries does not know.</summary>
        internal const string WorkflowEngineUnknownValue = "altinn.workflow_engine.unknown_value";

        /// <summary>Whether a wait on a workflow collection reached a decision before it ended.</summary>
        internal const string WorkflowEngineWaitDecided = "altinn.workflow_engine.wait.decided";

        /// <summary>How many attempts to follow a workflow collection's event stream failed.</summary>
        internal const string WorkflowEngineEventStreamFailedAttemptsCount =
            "altinn.workflow_engine.event_stream.failed_attempts.count";

        /// <summary>The ID of a workflow engine mailbox, the reply address of a service task.</summary>
        internal const string WorkflowEngineMailboxId = "altinn.workflow_engine.mailbox.id";

        /// <summary>The idempotency key of a message delivered into a workflow engine mailbox.</summary>
        internal const string WorkflowEngineMailboxMessageIdempotencyKey =
            "altinn.workflow_engine.mailbox.message.idempotency_key";

        /// <summary>The position of a message in a workflow engine mailbox.</summary>
        internal const string WorkflowEngineMailboxMessagePosition = "altinn.workflow_engine.mailbox.message.position";

        /// <summary>The status eFormidling reported for a shipment, such as <c>LEVERT</c>.</summary>
        internal const string EFormidlingShipmentStatus = "altinn.eformidling.shipment.status";

        /// <summary>The API version of the localtest the app runs against.</summary>
        internal const string LocaltestVersion = "altinn.localtest.version";

        /// <summary>The name of a secret file the platform provisions for the app.</summary>
        internal const string ProvisionedSecretFile = "altinn.provisioned_secret.file";

        /// <summary>The directory the app reads its provisioned secret files from.</summary>
        internal const string ProvisionedSecretDirectory = "altinn.provisioned_secret.directory";
    }
}
