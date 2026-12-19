using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Meety.Nexus.Server.Storage.Migrations
{
    /// <inheritdoc />
    public partial class NotificationBindings : Migration
    {
        // Fields, not array arguments: the image build does not see the .editorconfig that exempts migrations.
        private static readonly string[] DeviceAndProvider = ["device_id", "provider"];
        private static readonly string[] ProviderAndFingerprint = ["provider", "fingerprint"];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "notification_bindings",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    device_id = table.Column<Guid>(type: "uuid", nullable: false),
                    provider = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    format = table.Column<int>(type: "integer", nullable: false),
                    generation = table.Column<long>(type: "bigint", nullable: false),
                    registration = table.Column<string>(type: "character varying(8192)", maxLength: 8192, nullable: false),
                    fingerprint = table.Column<byte[]>(type: "bytea", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_notification_bindings", x => x.id);
                    table.ForeignKey(
                        name: "FK_notification_bindings_devices_device_id",
                        column: x => x.device_id,
                        principalTable: "devices",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_notification_bindings_device_id_provider",
                table: "notification_bindings",
                columns: DeviceAndProvider,
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_notification_bindings_provider_fingerprint",
                table: "notification_bindings",
                columns: ProviderAndFingerprint,
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "notification_bindings");
        }
    }
}
