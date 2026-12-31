using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Nms.Data.Migrations
{
    /// <inheritdoc />
    public partial class InterfaceAddresses : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_agent_interfaces_agent_id_name",
                schema: "nms",
                table: "agent_interfaces");

            migrationBuilder.CreateIndex(
                name: "IX_agent_interfaces_agent_id_name_address",
                schema: "nms",
                table: "agent_interfaces",
                columns: new[] { "agent_id", "name", "address" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_agent_interfaces_agent_id_name_address",
                schema: "nms",
                table: "agent_interfaces");

            migrationBuilder.CreateIndex(
                name: "IX_agent_interfaces_agent_id_name",
                schema: "nms",
                table: "agent_interfaces",
                columns: new[] { "agent_id", "name" },
                unique: true);
        }
    }
}
