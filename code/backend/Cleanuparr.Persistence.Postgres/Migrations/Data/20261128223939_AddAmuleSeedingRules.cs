using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Cleanuparr.Persistence.Postgres.Migrations.Data
{
    /// <inheritdoc />
    public partial class AddAmuleSeedingRules : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "amule_seeding_rules",
                schema: "data",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    download_client_config_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "text", nullable: false),
                    categories = table.Column<string>(type: "text", nullable: false),
                    tracker_patterns = table.Column<string>(type: "text", nullable: false),
                    priority = table.Column<int>(type: "integer", nullable: false),
                    privacy_type = table.Column<string>(type: "text", nullable: false),
                    max_ratio = table.Column<double>(type: "double precision", nullable: false),
                    min_seed_time = table.Column<double>(type: "double precision", nullable: false),
                    max_seed_time = table.Column<double>(type: "double precision", nullable: false),
                    delete_source_files = table.Column<bool>(type: "boolean", nullable: false),
                    action = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_amule_seeding_rules", x => x.id);
                    table.ForeignKey(
                        name: "fk_amule_seeding_rules_download_clients_download_client_config",
                        column: x => x.download_client_config_id,
                        principalSchema: "data",
                        principalTable: "download_clients",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_amule_seeding_rules_download_client_config_id",
                schema: "data",
                table: "amule_seeding_rules",
                column: "download_client_config_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "amule_seeding_rules",
                schema: "data");
        }
    }
}
