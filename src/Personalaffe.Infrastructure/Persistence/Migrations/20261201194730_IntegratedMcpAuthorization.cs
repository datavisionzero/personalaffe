using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Personalaffe.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class IntegratedMcpAuthorization : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "mcp_clients",
                columns: table => new
                {
                    client_id = table.Column<string>(type: "text", nullable: false),
                    client_name = table.Column<string>(type: "text", nullable: false),
                    redirect_uris = table.Column<string[]>(type: "text[]", nullable: false),
                    auth_method = table.Column<string>(type: "text", nullable: false),
                    secret_hash = table.Column<string>(type: "text", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    approved = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_mcp_clients", x => x.client_id);
                });

            migrationBuilder.CreateTable(
                name: "mcp_grants",
                columns: table => new
                {
                    agent_id = table.Column<Guid>(type: "uuid", nullable: false),
                    client_id = table.Column<string>(type: "text", nullable: false),
                    redirect_uri = table.Column<string>(type: "text", nullable: false),
                    resource = table.Column<string>(type: "text", nullable: false),
                    challenge = table.Column<string>(type: "text", nullable: false),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_mcp_grants", x => x.agent_id);
                    table.ForeignKey(
                        name: "FK_mcp_grants_agent_access_agent_id",
                        column: x => x.agent_id,
                        principalTable: "agent_access",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "mcp_credentials",
                columns: table => new
                {
                    digest = table.Column<byte[]>(type: "bytea", nullable: false),
                    agent_id = table.Column<Guid>(type: "uuid", nullable: false),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    consumed = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_mcp_credentials", x => x.digest);
                    table.ForeignKey(
                        name: "FK_mcp_credentials_mcp_grants_agent_id",
                        column: x => x.agent_id,
                        principalTable: "mcp_grants",
                        principalColumn: "agent_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_mcp_clients_created_at",
                table: "mcp_clients",
                column: "created_at",
                filter: "NOT approved");

            migrationBuilder.CreateIndex(
                name: "IX_mcp_credentials_agent_id",
                table: "mcp_credentials",
                column: "agent_id");

            migrationBuilder.CreateIndex(
                name: "IX_mcp_grants_expires_at",
                table: "mcp_grants",
                column: "expires_at");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "mcp_clients");

            migrationBuilder.DropTable(
                name: "mcp_credentials");

            migrationBuilder.DropTable(
                name: "mcp_grants");
        }
    }
}
