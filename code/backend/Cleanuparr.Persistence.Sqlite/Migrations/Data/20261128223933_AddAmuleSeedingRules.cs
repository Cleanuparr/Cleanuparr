using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Cleanuparr.Persistence.Migrations.Data
{
    /// <inheritdoc />
    public partial class AddAmuleSeedingRules : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "amule_seeding_rules",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "TEXT", nullable: false),
                    download_client_config_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    name = table.Column<string>(type: "TEXT", nullable: false),
                    categories = table.Column<string>(type: "TEXT", nullable: false),
                    tracker_patterns = table.Column<string>(type: "TEXT", nullable: false),
                    priority = table.Column<int>(type: "INTEGER", nullable: false),
                    privacy_type = table.Column<string>(type: "TEXT", nullable: false),
                    max_ratio = table.Column<double>(type: "REAL", nullable: false),
                    min_seed_time = table.Column<double>(type: "REAL", nullable: false),
                    max_seed_time = table.Column<double>(type: "REAL", nullable: false),
                    delete_source_files = table.Column<bool>(type: "INTEGER", nullable: false),
                    action = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_amule_seeding_rules", x => x.id);
                    table.ForeignKey(
                        name: "fk_amule_seeding_rules_download_clients_download_client_config_id",
                        column: x => x.download_client_config_id,
                        principalTable: "download_clients",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_amule_seeding_rules_download_client_config_id",
                table: "amule_seeding_rules",
                column: "download_client_config_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "amule_seeding_rules");
        }
    }
}
