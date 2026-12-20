using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Cleanuparr.Persistence.Postgres.Migrations.Data
{
    /// <inheritdoc />
    public partial class AddSystemHealthNotifications : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "on_app_updated",
                schema: "data",
                table: "notification_configs",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "on_arr_unreachable",
                schema: "data",
                table: "notification_configs",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "on_download_client_unreachable",
                schema: "data",
                table: "notification_configs",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "on_update_available",
                schema: "data",
                table: "notification_configs",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "last_notified_update_version",
                schema: "data",
                table: "general_configs",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "last_run_version",
                schema: "data",
                table: "general_configs",
                type: "text",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "on_app_updated",
                schema: "data",
                table: "notification_configs");

            migrationBuilder.DropColumn(
                name: "on_arr_unreachable",
                schema: "data",
                table: "notification_configs");

            migrationBuilder.DropColumn(
                name: "on_download_client_unreachable",
                schema: "data",
                table: "notification_configs");

            migrationBuilder.DropColumn(
                name: "on_update_available",
                schema: "data",
                table: "notification_configs");

            migrationBuilder.DropColumn(
                name: "last_notified_update_version",
                schema: "data",
                table: "general_configs");

            migrationBuilder.DropColumn(
                name: "last_run_version",
                schema: "data",
                table: "general_configs");
        }
    }
}
