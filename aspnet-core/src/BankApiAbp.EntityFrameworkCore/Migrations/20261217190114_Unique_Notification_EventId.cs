using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BankApiAbp.Migrations
{
    /// <inheritdoc />
    public partial class Unique_Notification_EventId : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Eski admin retry hatası aynı event için birden fazla bildirim yazmış
            // olabilir. Unique index'ten önce her event için en eski kayıt tutulur.
            migrationBuilder.Sql("""
                DELETE FROM "BankingTransferNotifications" a
                USING "BankingTransferNotifications" b
                WHERE a."EventId" = b."EventId"
                  AND (a."CreationTime", a."Id") > (b."CreationTime", b."Id");
                """);

            migrationBuilder.DropIndex(
                name: "IX_BankingTransferNotifications_EventId",
                table: "BankingTransferNotifications");

            migrationBuilder.CreateIndex(
                name: "IX_BankingTransferNotifications_EventId",
                table: "BankingTransferNotifications",
                column: "EventId",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_BankingTransferNotifications_EventId",
                table: "BankingTransferNotifications");

            migrationBuilder.CreateIndex(
                name: "IX_BankingTransferNotifications_EventId",
                table: "BankingTransferNotifications",
                column: "EventId");
        }
    }
}
