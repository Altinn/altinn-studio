using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Altinn.Studio.Designer.Migrations
{
    /// <inheritdoc />
    public partial class PublishedAppsCountsTable : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "published_apps_counts",
                schema: "designer",
                columns: table => new
                {
                    org = table.Column<string>(type: "character varying", nullable: false),
                    environment = table.Column<string>(type: "character varying", nullable: false),
                    counted_on = table.Column<DateOnly>(type: "date", nullable: false),
                    counted_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false),
                    app_count = table.Column<int>(type: "integer", nullable: false),
                    added_count = table.Column<int>(type: "integer", nullable: false),
                    removed_count = table.Column<int>(type: "integer", nullable: false),
                    apps = table.Column<string[]>(type: "character varying[]", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey(
                        "published_apps_counts_pkey",
                        x => new
                        {
                            x.environment,
                            x.counted_on,
                            x.org,
                        }
                    );
                }
            );

            migrationBuilder.Sql(
                "GRANT SELECT,INSERT,UPDATE,DELETE ON TABLE designer.published_apps_counts TO designer;"
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "published_apps_counts", schema: "designer");
        }
    }
}
