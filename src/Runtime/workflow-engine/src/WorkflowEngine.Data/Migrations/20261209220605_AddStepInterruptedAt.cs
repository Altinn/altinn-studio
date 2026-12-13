using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WorkflowEngine.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddStepInterruptedAt : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Nullable with no default, so metadata-only and cheap. IF NOT EXISTS keeps it re-runnable, as
            // AddStepFirstFailedAt explains. NULL on existing rows.
            migrationBuilder.Sql(
                """
                ALTER TABLE engine.steps
                    ADD COLUMN IF NOT EXISTS interrupted_at timestamp with time zone;
                """
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("ALTER TABLE engine.steps DROP COLUMN IF EXISTS interrupted_at;");
        }
    }
}
