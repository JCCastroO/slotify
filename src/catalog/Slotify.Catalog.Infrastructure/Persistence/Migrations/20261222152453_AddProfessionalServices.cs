using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Slotify.Catalog.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddProfessionalServices : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "professional_services",
                schema: "catalog",
                columns: table => new
                {
                    professional_id = table.Column<Guid>(type: "uuid", nullable: false),
                    service_id = table.Column<Guid>(type: "uuid", nullable: false),
                    business_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_professional_services", x => new { x.professional_id, x.service_id });
                    table.ForeignKey(
                        name: "fk_professional_services_professionals",
                        columns: x => new { x.business_id, x.professional_id },
                        principalSchema: "catalog",
                        principalTable: "professionals",
                        principalColumns: new[] { "business_id", "id" },
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_professional_services_services",
                        columns: x => new { x.business_id, x.service_id },
                        principalSchema: "catalog",
                        principalTable: "services",
                        principalColumns: new[] { "business_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_professional_services_business_professional",
                schema: "catalog",
                table: "professional_services",
                columns: new[] { "business_id", "professional_id" });

            migrationBuilder.CreateIndex(
                name: "ix_professional_services_business_service",
                schema: "catalog",
                table: "professional_services",
                columns: new[] { "business_id", "service_id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "professional_services",
                schema: "catalog");
        }
    }
}
