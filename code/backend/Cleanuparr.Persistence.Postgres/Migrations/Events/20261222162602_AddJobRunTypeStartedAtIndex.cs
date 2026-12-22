using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Cleanuparr.Persistence.Postgres.Migrations.Events
{
    /// <inheritdoc />
    public partial class AddJobRunTypeStartedAtIndex : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_job_runs_type",
                schema: "events",
                table: "job_runs");

            migrationBuilder.CreateIndex(
                name: "ix_job_runs_type_started_at",
                schema: "events",
                table: "job_runs",
                columns: new[] { "type", "started_at" },
                descending: new[] { false, true });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_job_runs_type_started_at",
                schema: "events",
                table: "job_runs");

            migrationBuilder.CreateIndex(
                name: "ix_job_runs_type",
                schema: "events",
                table: "job_runs",
                column: "type");
        }
    }
}
