using Altinn.App.Core.Internal.WorkflowEngine.Commands;

namespace Altinn.App.Core.Tests.Internal.WorkflowEngine;

internal static class CommittedVerdict
{
    public static WorkflowEngineCommandResult AfterCommit(this WorkflowEngineCommandResult result) =>
        result is DecidedWorkflowEngineCommandResult decided ? decided.Derive(decided.Verdict) : result;
}
