using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Cleanuparr.Persistence.Migrations.Data
{
    /// <inheritdoc />
    public partial class AddSystemHealthNotifications : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "on_app_updated",
                table: "notification_configs",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "on_arr_unreachable",
                table: "notification_configs",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "on_download_client_unreachable",
                table: "notification_configs",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "on_update_available",
                table: "notification_configs",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "last_notified_update_version",
                table: "general_configs",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "last_run_version",
                table: "general_configs",
                type: "TEXT",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "on_app_updated",
                table: "notification_configs");

            migrationBuilder.DropColumn(
                name: "on_arr_unreachable",
                table: "notification_configs");

            migrationBuilder.DropColumn(
                name: "on_download_client_unreachable",
                table: "notification_configs");

            migrationBuilder.DropColumn(
                name: "on_update_available",
                table: "notification_configs");

            migrationBuilder.DropColumn(
                name: "last_notified_update_version",
                table: "general_configs");

            migrationBuilder.DropColumn(
                name: "last_run_version",
                table: "general_configs");
        }
    }
}
