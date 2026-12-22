using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BankApiAbp.Migrations
{
    /// <inheritdoc />
    public partial class Ledger_Adjustments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "AcknowledgedChainBreakCount",
                table: "AppReconciliationRuns",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateTable(
                name: "AppLedgerAdjustments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    AccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    Reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    Difference = table.Column<decimal>(type: "numeric(18,2)", nullable: false),
                    LedgerEntryId = table.Column<Guid>(type: "uuid", nullable: true),
                    AcknowledgedChainBreakCount = table.Column<int>(type: "integer", nullable: false),
                    ExtraProperties = table.Column<string>(type: "text", nullable: false),
                    ConcurrencyStamp = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    CreationTime = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatorId = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AppLedgerAdjustments", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AppLedgerAdjustments_Accounts_AccountId",
                        column: x => x.AccountId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "AppLedgerChainBreakAcknowledgements",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    AdjustmentId = table.Column<Guid>(type: "uuid", nullable: false),
                    LedgerEntryId = table.Column<Guid>(type: "uuid", nullable: false),
                    Expected = table.Column<decimal>(type: "numeric(18,2)", nullable: false),
                    Actual = table.Column<decimal>(type: "numeric(18,2)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AppLedgerChainBreakAcknowledgements", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AppLedgerChainBreakAcknowledgements_AppLedgerAdjustments_Ad~",
                        column: x => x.AdjustmentId,
                        principalTable: "AppLedgerAdjustments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AppLedgerAdjustments_AccountId",
                table: "AppLedgerAdjustments",
                column: "AccountId");

            migrationBuilder.CreateIndex(
                name: "IX_AppLedgerChainBreakAcknowledgements_AdjustmentId",
                table: "AppLedgerChainBreakAcknowledgements",
                column: "AdjustmentId");

            migrationBuilder.CreateIndex(
                name: "IX_AppLedgerChainBreakAcknowledgements_LedgerEntryId",
                table: "AppLedgerChainBreakAcknowledgements",
                column: "LedgerEntryId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AppLedgerChainBreakAcknowledgements");

            migrationBuilder.DropTable(
                name: "AppLedgerAdjustments");

            migrationBuilder.DropColumn(
                name: "AcknowledgedChainBreakCount",
                table: "AppReconciliationRuns");
        }
    }
}
