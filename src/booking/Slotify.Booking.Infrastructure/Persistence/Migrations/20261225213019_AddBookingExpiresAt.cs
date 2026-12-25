using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Slotify.Booking.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddBookingExpiresAt : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "expires_at",
                schema: "booking",
                table: "bookings",
                type: "timestamptz",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_bookings_pending_expires_at",
                schema: "booking",
                table: "bookings",
                column: "expires_at",
                filter: "status = 'pending'");

            migrationBuilder.AddCheckConstraint(
                name: "ck_bookings_expires_at",
                schema: "booking",
                table: "bookings",
                sql: "status <> 'pending' OR expires_at IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_bookings_pending_expires_at",
                schema: "booking",
                table: "bookings");

            migrationBuilder.DropCheckConstraint(
                name: "ck_bookings_expires_at",
                schema: "booking",
                table: "bookings");

            migrationBuilder.DropColumn(
                name: "expires_at",
                schema: "booking",
                table: "bookings");
        }
    }
}
