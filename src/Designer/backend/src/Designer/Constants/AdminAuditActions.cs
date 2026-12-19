namespace Altinn.Studio.Designer.Constants;

public static class AdminAuditActions
{
    public const string DeleteInstance = "delete_instance";
    public const string ResumeWorkflow = "resume_workflow";
    public const string NudgeWorkflow = "nudge_workflow";
    public const string FailWorkflow = "fail_workflow";
    public const string ResumeFailedWorkflows = "resume_failed_workflows";
}

public static class AdminAuditStatuses
{
    public const string Requested = "requested";
    public const string Completed = "completed";
    public const string Failed = "failed";
}
