using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BankApiAbp.Migrations
{
    /// <inheritdoc />
    public partial class Card_Number_Protection : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_DebitCards_CardNo",
                table: "DebitCards");

            migrationBuilder.DropIndex(
                name: "IX_CreditCards_CardNo",
                table: "CreditCards");

            migrationBuilder.AlterColumn<string>(
                name: "CardNo",
                table: "DebitCards",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "character varying(16)",
                oldMaxLength: 16);

            migrationBuilder.AddColumn<string>(
                name: "CardNumberEncrypted",
                table: "DebitCards",
                type: "character varying(256)",
                maxLength: 256,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CardNumberFingerprint",
                table: "DebitCards",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CardToken",
                table: "DebitCards",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Last4",
                table: "DebitCards",
                type: "character varying(4)",
                maxLength: 4,
                nullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "CardNo",
                table: "CreditCards",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "character varying(16)",
                oldMaxLength: 16);

            migrationBuilder.AddColumn<string>(
                name: "CardNumberEncrypted",
                table: "CreditCards",
                type: "character varying(256)",
                maxLength: 256,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CardNumberFingerprint",
                table: "CreditCards",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CardToken",
                table: "CreditCards",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Last4",
                table: "CreditCards",
                type: "character varying(4)",
                maxLength: 4,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_DebitCards_CardNumberFingerprint",
                table: "DebitCards",
                column: "CardNumberFingerprint",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_DebitCards_CardToken",
                table: "DebitCards",
                column: "CardToken",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CreditCards_CardNumberFingerprint",
                table: "CreditCards",
                column: "CardNumberFingerprint",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CreditCards_CardToken",
                table: "CreditCards",
                column: "CardToken",
                unique: true);
        }

        /// <inheritdoc />
        // Not: Down, açık kart numarasını geri getiremez. DbMigrator kartları korumalı alanlara
        // taşıyıp "CardNo"yu boşalttıktan sonra geri dönüş için şifreli değerin anahtarla
        // açılması gerekir; bu migration bunu yapmaz.
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_DebitCards_CardNumberFingerprint",
                table: "DebitCards");

            migrationBuilder.DropIndex(
                name: "IX_DebitCards_CardToken",
                table: "DebitCards");

            migrationBuilder.DropIndex(
                name: "IX_CreditCards_CardNumberFingerprint",
                table: "CreditCards");

            migrationBuilder.DropIndex(
                name: "IX_CreditCards_CardToken",
                table: "CreditCards");

            migrationBuilder.DropColumn(
                name: "CardNumberEncrypted",
                table: "DebitCards");

            migrationBuilder.DropColumn(
                name: "CardNumberFingerprint",
                table: "DebitCards");

            migrationBuilder.DropColumn(
                name: "CardToken",
                table: "DebitCards");

            migrationBuilder.DropColumn(
                name: "Last4",
                table: "DebitCards");

            migrationBuilder.DropColumn(
                name: "CardNumberEncrypted",
                table: "CreditCards");

            migrationBuilder.DropColumn(
                name: "CardNumberFingerprint",
                table: "CreditCards");

            migrationBuilder.DropColumn(
                name: "CardToken",
                table: "CreditCards");

            migrationBuilder.DropColumn(
                name: "Last4",
                table: "CreditCards");

            migrationBuilder.AlterColumn<string>(
                name: "CardNo",
                table: "DebitCards",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "",
                oldClrType: typeof(string),
                oldType: "character varying(16)",
                oldMaxLength: 16,
                oldNullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "CardNo",
                table: "CreditCards",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "",
                oldClrType: typeof(string),
                oldType: "character varying(16)",
                oldMaxLength: 16,
                oldNullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_DebitCards_CardNo",
                table: "DebitCards",
                column: "CardNo",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CreditCards_CardNo",
                table: "CreditCards",
                column: "CardNo",
                unique: true);
        }
    }
}
