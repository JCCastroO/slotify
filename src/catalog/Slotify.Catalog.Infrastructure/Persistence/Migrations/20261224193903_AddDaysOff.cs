using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Slotify.Catalog.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddDaysOff : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterDatabase()
                .Annotation("Npgsql:PostgresExtension:btree_gist", ",,")
                .Annotation("Npgsql:PostgresExtension:citext", ",,")
                .OldAnnotation("Npgsql:PostgresExtension:citext", ",,");

            migrationBuilder.CreateTable(
                name: "days_off",
                schema: "catalog",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    business_id = table.Column<Guid>(type: "uuid", nullable: false),
                    professional_id = table.Column<Guid>(type: "uuid", nullable: false),
                    start_date = table.Column<DateOnly>(type: "date", nullable: false),
                    end_date = table.Column<DateOnly>(type: "date", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_days_off", x => x.id);
                    table.CheckConstraint("ck_days_off_range", "start_date <= end_date AND end_date - start_date <= 365");
                    table.ForeignKey(
                        name: "fk_days_off_professionals",
                        columns: x => new { x.business_id, x.professional_id },
                        principalSchema: "catalog",
                        principalTable: "professionals",
                        principalColumns: new[] { "business_id", "id" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_days_off_business_professional",
                schema: "catalog",
                table: "days_off",
                columns: new[] { "business_id", "professional_id" });

            migrationBuilder.Sql(
                "ALTER TABLE catalog.days_off ADD CONSTRAINT ex_days_off_no_overlap " +
                "EXCLUDE USING gist (professional_id WITH =, daterange(start_date, end_date, '[]') WITH &&)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "days_off",
                schema: "catalog");
        }
    }
}
