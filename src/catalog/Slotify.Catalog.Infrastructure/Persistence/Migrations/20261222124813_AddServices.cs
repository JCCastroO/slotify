using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Slotify.Catalog.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddServices : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "services",
                schema: "catalog",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    business_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "citext", nullable: false),
                    duration_minutes = table.Column<int>(type: "integer", nullable: false),
                    price_in_cents = table.Column<int>(type: "integer", nullable: false),
                    currency = table.Column<string>(type: "char(3)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_services", x => x.id);
                    table.UniqueConstraint("ak_services_business_id", x => new { x.business_id, x.id });
                    table.CheckConstraint("ck_services_currency", "currency = 'BRL'");
                    table.CheckConstraint("ck_services_duration", "duration_minutes BETWEEN 5 AND 480 AND duration_minutes % 5 = 0");
                    table.CheckConstraint("ck_services_name_length", "char_length(name) BETWEEN 1 AND 100");
                    table.CheckConstraint("ck_services_price", "price_in_cents BETWEEN 0 AND 10000000");
                    table.ForeignKey(
                        name: "fk_services_businesses",
                        column: x => x.business_id,
                        principalSchema: "catalog",
                        principalTable: "businesses",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ux_services_business_name",
                schema: "catalog",
                table: "services",
                columns: new[] { "business_id", "name" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "services",
                schema: "catalog");
        }
    }
}
