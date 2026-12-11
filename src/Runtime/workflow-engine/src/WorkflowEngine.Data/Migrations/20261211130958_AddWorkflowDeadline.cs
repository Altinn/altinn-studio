using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WorkflowEngine.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddWorkflowDeadline : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Nullable with no default, so metadata-only on PostgreSQL 11+. IF NOT EXISTS keeps the
            // migration re-runnable like every other engine migration.
            migrationBuilder.Sql(
                """
                ALTER TABLE engine.workflows
                    ADD COLUMN IF NOT EXISTS deadline timestamp with time zone;
                """
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("ALTER TABLE engine.workflows DROP COLUMN IF EXISTS deadline;");
        }
    }
}
