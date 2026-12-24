using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Slotify.Catalog.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddWorkingIntervals : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "working_intervals",
                schema: "catalog",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    business_id = table.Column<Guid>(type: "uuid", nullable: false),
                    professional_id = table.Column<Guid>(type: "uuid", nullable: false),
                    day_of_week = table.Column<short>(type: "smallint", nullable: false),
                    start_time = table.Column<TimeOnly>(type: "time(0) without time zone", nullable: false),
                    end_time = table.Column<TimeOnly>(type: "time(0) without time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_working_intervals", x => x.id);
                    table.CheckConstraint("ck_working_intervals_day_of_week", "day_of_week BETWEEN 1 AND 7");
                    table.CheckConstraint("ck_working_intervals_grid", "date_part('minute', start_time)::int % 5 = 0 AND date_part('second', start_time) = 0 AND date_part('minute', end_time)::int % 5 = 0 AND date_part('second', end_time) = 0");
                    table.CheckConstraint("ck_working_intervals_range", "start_time < end_time AND end_time <= '23:55'");
                    table.ForeignKey(
                        name: "fk_working_intervals_professionals",
                        columns: x => new { x.business_id, x.professional_id },
                        principalSchema: "catalog",
                        principalTable: "professionals",
                        principalColumns: new[] { "business_id", "id" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_working_intervals_business_professional",
                schema: "catalog",
                table: "working_intervals",
                columns: new[] { "business_id", "professional_id" });

            migrationBuilder.CreateIndex(
                name: "ux_working_intervals_professional_day_start",
                schema: "catalog",
                table: "working_intervals",
                columns: new[] { "professional_id", "day_of_week", "start_time" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "working_intervals",
                schema: "catalog");
        }
    }
}
