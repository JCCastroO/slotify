using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Slotify.Booking.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddBookingsNoOverlap : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterDatabase()
                .Annotation("Npgsql:PostgresExtension:btree_gist", ",,");

            migrationBuilder.Sql(
                "ALTER TABLE booking.bookings ADD CONSTRAINT ex_bookings_no_overlap " +
                "EXCLUDE USING gist (professional_id WITH =, tstzrange(starts_at, ends_at, '[)') WITH &&) " +
                "WHERE (status IN ('pending', 'confirmed'))");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("ALTER TABLE booking.bookings DROP CONSTRAINT ex_bookings_no_overlap");
        }
    }
}
