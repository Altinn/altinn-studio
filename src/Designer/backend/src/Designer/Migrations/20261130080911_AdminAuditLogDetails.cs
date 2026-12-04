using Altinn.Studio.Designer.Migrations.SqlScripts;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Altinn.Studio.Designer.Migrations
{
    /// <inheritdoc />
    public partial class AdminAuditLogDetails : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<string>(
                name: "instance_id",
                schema: "designer",
                table: "admin_audit_log",
                type: "character varying",
                nullable: true,
                oldClrType: typeof(string),
                oldType: "character varying"
            );

            migrationBuilder.AddColumn<string>(
                name: "details",
                schema: "designer",
                table: "admin_audit_log",
                type: "jsonb",
                nullable: true
            );

            migrationBuilder.AddColumn<string>(
                name: "outcome",
                schema: "designer",
                table: "admin_audit_log",
                type: "jsonb",
                nullable: true
            );

            migrationBuilder.Sql(SqlScriptsReadHelper.ReadSqlScript("AdminAuditLog/grant-outcome-update.sql"));
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(name: "outcome", schema: "designer", table: "admin_audit_log");

            migrationBuilder.DropColumn(name: "details", schema: "designer", table: "admin_audit_log");

            migrationBuilder.AlterColumn<string>(
                name: "instance_id",
                schema: "designer",
                table: "admin_audit_log",
                type: "character varying",
                nullable: false,
                defaultValue: "",
                oldClrType: typeof(string),
                oldType: "character varying",
                oldNullable: true
            );
        }
    }
}
