using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Meety.Nexus.Server.Storage.Migrations
{
    /// <inheritdoc />
    public partial class NotifiedCalls : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_calls_open_until_deadline",
                table: "calls");

            migrationBuilder.DropCheckConstraint(
                name: "ck_calls_open_with_both",
                table: "calls");

            migrationBuilder.DropCheckConstraint(
                name: "ck_calls_state",
                table: "calls");

            migrationBuilder.AddCheckConstraint(
                name: "ck_calls_open_until_deadline",
                table: "calls",
                sql: "(state IN ('connecting', 'notified', 'ringing', 'provisioning', 'ready')) = (deadline IS NOT NULL) AND (state IN ('connecting', 'notified', 'ringing', 'provisioning', 'ready')) = (ended_at IS NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_calls_open_with_both",
                table: "calls",
                sql: "NOT (state IN ('connecting', 'notified', 'ringing', 'provisioning', 'ready')) OR (caller_id IS NOT NULL AND recipient_id IS NOT NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_calls_state",
                table: "calls",
                sql: "state IN ('connecting', 'notified', 'ringing', 'provisioning', 'ready') OR state IN ('busy', 'unavailable', 'missed', 'declined', 'cancelled', 'failed', 'ended')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_calls_open_until_deadline",
                table: "calls");

            migrationBuilder.DropCheckConstraint(
                name: "ck_calls_open_with_both",
                table: "calls");

            migrationBuilder.DropCheckConstraint(
                name: "ck_calls_state",
                table: "calls");

            migrationBuilder.AddCheckConstraint(
                name: "ck_calls_open_until_deadline",
                table: "calls",
                sql: "(state IN ('connecting', 'ringing', 'provisioning', 'ready')) = (deadline IS NOT NULL) AND (state IN ('connecting', 'ringing', 'provisioning', 'ready')) = (ended_at IS NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_calls_open_with_both",
                table: "calls",
                sql: "NOT (state IN ('connecting', 'ringing', 'provisioning', 'ready')) OR (caller_id IS NOT NULL AND recipient_id IS NOT NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_calls_state",
                table: "calls",
                sql: "state IN ('connecting', 'ringing', 'provisioning', 'ready') OR state IN ('busy', 'unavailable', 'missed', 'declined', 'cancelled', 'failed', 'ended')");
        }
    }
}
