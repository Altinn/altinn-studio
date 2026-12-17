using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WorkflowEngine.Data.Migrations;

/// <inheritdoc />
public partial class _20261217141915_RemoveAbandonedStatus : Migration
{
    private const string IndexName = "ix_workflows_updated_at";
    private const string StagingIndexName = $"{IndexName}_new";

    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // 7 was Abandoned, which nothing writes any more. A retained one reads as Failed, and updated_at stays, so
        // retention deletes it when it would have. Workflows only: abandon never wrote a step's status.
        migrationBuilder.Sql("UPDATE engine.workflows SET status = 4 WHERE status = 7;");

        ReplaceIndexConcurrently(migrationBuilder, "status IN (3, 4, 5, 6)");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        ReplaceIndexConcurrently(migrationBuilder, "status IN (3, 4, 5, 6, 7)");
    }

    /// <summary>
    /// Rebuilds the index with another filter without blocking writes to the engine's hot table: the replacement is
    /// built concurrently under a staging name and renamed into place, so the old index serves queries until then.
    /// Re-runnable: concurrent index work runs outside the migration's transaction, so a failed build leaves the
    /// migration unrecorded and an INVALID staging index, which the next startup's re-run drops first.
    /// </summary>
    private static void ReplaceIndexConcurrently(MigrationBuilder migrationBuilder, string filter)
    {
        migrationBuilder.Sql(
            $"DROP INDEX CONCURRENTLY IF EXISTS engine.{StagingIndexName};",
            suppressTransaction: true
        );
        migrationBuilder.Sql(
            $"""
            CREATE INDEX CONCURRENTLY {StagingIndexName}
                ON engine.workflows (updated_at)
                WHERE {filter};
            """,
            suppressTransaction: true
        );
        migrationBuilder.Sql($"DROP INDEX CONCURRENTLY IF EXISTS engine.{IndexName};", suppressTransaction: true);
        migrationBuilder.Sql(
            $"ALTER INDEX engine.{StagingIndexName} RENAME TO {IndexName};",
            suppressTransaction: true
        );
    }
}
