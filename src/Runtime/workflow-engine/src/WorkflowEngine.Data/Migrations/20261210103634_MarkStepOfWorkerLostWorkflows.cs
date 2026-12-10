using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WorkflowEngine.Data.Migrations
{
    /// <inheritdoc />
    public partial class MarkStepOfWorkerLostWorkflows : Migration
    {
        internal const string CompleteWorkflowsSql = """
            UPDATE engine.workflows w
            SET status = 3
            WHERE w.status = 4
              AND EXISTS (SELECT 1 FROM engine.steps c WHERE c.job_id = w.id)
              AND NOT EXISTS (SELECT 1 FROM engine.steps c WHERE c.job_id = w.id AND c.status <> 3);
            """;

        internal const string MarkStepsSql = """
            UPDATE engine.steps s
            SET status = 4,
                error_history = CASE
                                    WHEN jsonb_typeof(s.error_history) = 'array' THEN s.error_history
                                    ELSE '[]'::jsonb
                                END || jsonb_build_array(
                                    jsonb_build_object(
                                        'timestamp', stopped_on.failed_at,
                                        'message', 'The engine failed the workflow: the worker that ran this step stopped responding on every attempt the engine allows. The step may have run in part.',
                                        'httpStatusCode', NULL,
                                        'wasRetryable', false,
                                        'errorType', 'WorkflowEngine.WorkerLost'
                                    )
                                )
            FROM (
                SELECT DISTINCT ON (c.job_id) c.id, COALESCE(w.updated_at, w.created_at) AS failed_at
                FROM engine.workflows w
                JOIN engine.steps c ON c.job_id = w.id
                WHERE w.status = 4
                  AND c.status <> 3
                  AND NOT EXISTS (
                      SELECT 1 FROM engine.steps f WHERE f.job_id = w.id AND f.status = 4
                  )
                ORDER BY c.job_id, c.processing_order
            ) stopped_on
            WHERE s.id = stopped_on.id;
            """;

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Until now the sweep that fails a workflow whose worker keeps going silent left its steps as they
            // were, so the workflow was Failed with no failed step, and the failure groups and a collection's
            // latest failure did not see it. The sweep now settles the workflow on what its steps say, and this
            // does the same for the workflows it failed before. Statuses are 4 for Failed and 3 for Completed.
            //
            // A workflow whose steps all completed had finished its work when its worker stopped, before the
            // workflow's own status was saved. It becomes Completed and keeps the time it was failed, which is
            // when it finished. The dependency recovery sweep then releases the workflows that waited for it.
            migrationBuilder.Sql(CompleteWorkflowsSql);

            // Any other gets the step it was on failed: the first step that has not completed, since steps run in
            // order. The entry carries the time the workflow failed. The message and the error type are the ones
            // DbMaintenanceService writes.
            migrationBuilder.Sql(MarkStepsSql);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Nothing to take back: the steps stay failed with their entry, which the older engine reads as any
            // other failed step, and a workflow whose steps all completed stays Completed.
        }
    }
}
