using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Meety.Nexus.Server.Storage.Migrations
{
    /// <inheritdoc />
    public partial class Calls : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "calls",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    type = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    caller_id = table.Column<Guid>(type: "uuid", nullable: false),
                    recipient_id = table.Column<Guid>(type: "uuid", nullable: false),
                    state = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    accepted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ended_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    deadline = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    calling_device_id = table.Column<Guid>(type: "uuid", nullable: true),
                    accepting_device_id = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_calls", x => x.id);
                    table.CheckConstraint("ck_calls_open_until_deadline", "(state IN ('connecting', 'ringing', 'provisioning', 'ready')) = (deadline IS NOT NULL) AND (state IN ('connecting', 'ringing', 'provisioning', 'ready')) = (ended_at IS NULL)");
                    table.CheckConstraint("ck_calls_state", "state IN ('connecting', 'ringing', 'provisioning', 'ready') OR state IN ('busy', 'unavailable', 'missed', 'declined', 'cancelled', 'failed', 'ended')");
                    table.CheckConstraint("ck_calls_two_people", "caller_id <> recipient_id");
                    table.CheckConstraint("ck_calls_type", "type IN ('audio', 'video')");
                    table.ForeignKey(
                        name: "FK_calls_devices_accepting_device_id",
                        column: x => x.accepting_device_id,
                        principalTable: "devices",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_calls_devices_calling_device_id",
                        column: x => x.calling_device_id,
                        principalTable: "devices",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_calls_users_caller_id",
                        column: x => x.caller_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_calls_users_recipient_id",
                        column: x => x.recipient_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "active_calls",
                columns: table => new
                {
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    call_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_active_calls", x => x.user_id);
                    table.ForeignKey(
                        name: "FK_active_calls_calls_call_id",
                        column: x => x.call_id,
                        principalTable: "calls",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_active_calls_users_user_id",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ringing_reports",
                columns: table => new
                {
                    call_id = table.Column<Guid>(type: "uuid", nullable: false),
                    device_id = table.Column<Guid>(type: "uuid", nullable: false),
                    at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ringing_reports", x => new { x.call_id, x.device_id });
                    table.ForeignKey(
                        name: "FK_ringing_reports_calls_call_id",
                        column: x => x.call_id,
                        principalTable: "calls",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_ringing_reports_devices_device_id",
                        column: x => x.device_id,
                        principalTable: "devices",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "start_requests",
                columns: table => new
                {
                    device_id = table.Column<Guid>(type: "uuid", nullable: false),
                    request_id = table.Column<Guid>(type: "uuid", nullable: false),
                    call_id = table.Column<Guid>(type: "uuid", nullable: false),
                    recipient_id = table.Column<Guid>(type: "uuid", nullable: false),
                    type = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    ended_call_id = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_start_requests", x => new { x.device_id, x.request_id });
                    table.ForeignKey(
                        name: "FK_start_requests_calls_call_id",
                        column: x => x.call_id,
                        principalTable: "calls",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_start_requests_devices_device_id",
                        column: x => x.device_id,
                        principalTable: "devices",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_active_calls_call_id",
                table: "active_calls",
                column: "call_id");

            migrationBuilder.CreateIndex(
                name: "IX_calls_accepting_device_id",
                table: "calls",
                column: "accepting_device_id");

            migrationBuilder.CreateIndex(
                name: "IX_calls_caller_id",
                table: "calls",
                column: "caller_id");

            migrationBuilder.CreateIndex(
                name: "IX_calls_calling_device_id",
                table: "calls",
                column: "calling_device_id");

            migrationBuilder.CreateIndex(
                name: "IX_calls_deadline",
                table: "calls",
                column: "deadline",
                filter: "deadline IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_calls_recipient_id",
                table: "calls",
                column: "recipient_id");

            migrationBuilder.CreateIndex(
                name: "IX_ringing_reports_device_id",
                table: "ringing_reports",
                column: "device_id");

            migrationBuilder.CreateIndex(
                name: "IX_start_requests_call_id",
                table: "start_requests",
                column: "call_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "active_calls");

            migrationBuilder.DropTable(
                name: "ringing_reports");

            migrationBuilder.DropTable(
                name: "start_requests");

            migrationBuilder.DropTable(
                name: "calls");
        }
    }
}
