using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Slotify.Payments.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCharges : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "payments");

            migrationBuilder.CreateTable(
                name: "charges",
                schema: "payments",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    booking_id = table.Column<Guid>(type: "uuid", nullable: false),
                    txid = table.Column<string>(type: "character varying(35)", maxLength: 35, nullable: false),
                    pix_code = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    amount_in_cents = table.Column<int>(type: "integer", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false),
                    paid_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_charges", x => x.id);
                    table.CheckConstraint("ck_charges_amount", "amount_in_cents > 0 AND amount_in_cents <= 3000000");
                    table.CheckConstraint("ck_charges_paid", "(status IN ('paid', 'refunded')) = (paid_at IS NOT NULL)");
                    table.CheckConstraint("ck_charges_status", "status IN ('pending', 'paid', 'amount_mismatch', 'refunded')");
                    table.CheckConstraint("ck_charges_version", "version >= 1");
                });

            migrationBuilder.CreateTable(
                name: "webhook_events",
                schema: "payments",
                columns: table => new
                {
                    event_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    txid = table.Column<string>(type: "character varying(35)", maxLength: 35, nullable: false),
                    received_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false),
                    processed_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_webhook_events", x => x.event_id);
                    table.CheckConstraint("ck_webhook_events_event_id", "event_id ~ '^[!-~]+$'");
                });

            migrationBuilder.CreateIndex(
                name: "ux_charges_booking_id",
                schema: "payments",
                table: "charges",
                column: "booking_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_charges_txid",
                schema: "payments",
                table: "charges",
                column: "txid",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "charges",
                schema: "payments");

            migrationBuilder.DropTable(
                name: "webhook_events",
                schema: "payments");
        }
    }
}
