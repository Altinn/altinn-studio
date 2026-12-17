using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WorkflowEngine.Data.Migrations;

/// <inheritdoc />
public partial class _20261217141915_RemoveAbandonedStatus : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // 7 was Abandoned, which nothing writes any more. A retained one reads as Failed, and updated_at stays, so
        // retention deletes it when it would have. Workflows only: abandon never wrote a step's status.
        migrationBuilder.Sql("UPDATE engine.workflows SET status = 4 WHERE status = 7;");

        migrationBuilder.DropIndex(name: "ix_workflows_updated_at", schema: "engine", table: "workflows");

        migrationBuilder.CreateIndex(
            name: "ix_workflows_updated_at",
            schema: "engine",
            table: "workflows",
            column: "updated_at",
            filter: "status IN (3, 4, 5, 6)"
        );
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(name: "ix_workflows_updated_at", schema: "engine", table: "workflows");

        migrationBuilder.CreateIndex(
            name: "ix_workflows_updated_at",
            schema: "engine",
            table: "workflows",
            column: "updated_at",
            filter: "status IN (3, 4, 5, 6, 7)"
        );
    }
}
