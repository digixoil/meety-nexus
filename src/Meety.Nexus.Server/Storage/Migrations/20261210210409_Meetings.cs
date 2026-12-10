using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Meety.Nexus.Server.Storage.Migrations
{
    /// <inheritdoc />
    public partial class Meetings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "failure",
                table: "calls",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "meeting_link",
                table: "calls",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "meeting_requested_at",
                table: "calls",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "data_protection_keys",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    friendly_name = table.Column<string>(type: "text", nullable: true),
                    xml = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_data_protection_keys", x => x.id);
                });

            migrationBuilder.AddCheckConstraint(
                name: "ck_calls_failure",
                table: "calls",
                sql: "failure IS NULL OR (state = 'failed' AND failure IN ('nofreemeeting', 'unavailable'))");

            migrationBuilder.AddCheckConstraint(
                name: "ck_calls_link_while_ready",
                table: "calls",
                sql: "(state = 'ready') = (meeting_link IS NOT NULL)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "data_protection_keys");

            migrationBuilder.DropCheckConstraint(
                name: "ck_calls_failure",
                table: "calls");

            migrationBuilder.DropCheckConstraint(
                name: "ck_calls_link_while_ready",
                table: "calls");

            migrationBuilder.DropColumn(
                name: "failure",
                table: "calls");

            migrationBuilder.DropColumn(
                name: "meeting_link",
                table: "calls");

            migrationBuilder.DropColumn(
                name: "meeting_requested_at",
                table: "calls");
        }
    }
}
