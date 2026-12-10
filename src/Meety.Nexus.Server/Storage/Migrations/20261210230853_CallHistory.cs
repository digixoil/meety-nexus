using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Meety.Nexus.Server.Storage.Migrations
{
    /// <inheritdoc />
    public partial class CallHistory : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_calls_users_caller_id",
                table: "calls");

            migrationBuilder.DropForeignKey(
                name: "FK_calls_users_recipient_id",
                table: "calls");

            migrationBuilder.AlterColumn<Guid>(
                name: "recipient_id",
                table: "calls",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AlterColumn<Guid>(
                name: "caller_id",
                table: "calls",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AddColumn<bool>(
                name: "cleared_by_caller",
                table: "calls",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "cleared_by_recipient",
                table: "calls",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "seen_by_recipient",
                table: "calls",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddCheckConstraint(
                name: "ck_calls_open_with_both",
                table: "calls",
                sql: "NOT (state IN ('connecting', 'ringing', 'provisioning', 'ready')) OR (caller_id IS NOT NULL AND recipient_id IS NOT NULL)");

            migrationBuilder.AddForeignKey(
                name: "FK_calls_users_caller_id",
                table: "calls",
                column: "caller_id",
                principalTable: "users",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_calls_users_recipient_id",
                table: "calls",
                column: "recipient_id",
                principalTable: "users",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_calls_users_caller_id",
                table: "calls");

            migrationBuilder.DropForeignKey(
                name: "FK_calls_users_recipient_id",
                table: "calls");

            migrationBuilder.DropCheckConstraint(
                name: "ck_calls_open_with_both",
                table: "calls");

            migrationBuilder.DropColumn(
                name: "cleared_by_caller",
                table: "calls");

            migrationBuilder.DropColumn(
                name: "cleared_by_recipient",
                table: "calls");

            migrationBuilder.DropColumn(
                name: "seen_by_recipient",
                table: "calls");

            migrationBuilder.AlterColumn<Guid>(
                name: "recipient_id",
                table: "calls",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "caller_id",
                table: "calls",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.AddForeignKey(
                name: "FK_calls_users_caller_id",
                table: "calls",
                column: "caller_id",
                principalTable: "users",
                principalColumn: "id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_calls_users_recipient_id",
                table: "calls",
                column: "recipient_id",
                principalTable: "users",
                principalColumn: "id",
                onDelete: ReferentialAction.Cascade);
        }
    }
}
