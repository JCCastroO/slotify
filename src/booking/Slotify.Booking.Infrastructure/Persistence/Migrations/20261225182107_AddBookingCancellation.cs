using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Slotify.Booking.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddBookingCancellation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "cancelled_at",
                schema: "booking",
                table: "bookings",
                type: "timestamptz",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "cancelled_by",
                schema: "booking",
                table: "bookings",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_bookings_cancellation",
                schema: "booking",
                table: "bookings",
                sql: "(status = 'cancelled') = (cancelled_at IS NOT NULL AND cancelled_by IS NOT NULL) AND ((cancelled_at IS NULL) = (cancelled_by IS NULL))");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_bookings_cancellation",
                schema: "booking",
                table: "bookings");

            migrationBuilder.DropColumn(
                name: "cancelled_at",
                schema: "booking",
                table: "bookings");

            migrationBuilder.DropColumn(
                name: "cancelled_by",
                schema: "booking",
                table: "bookings");
        }
    }
}
