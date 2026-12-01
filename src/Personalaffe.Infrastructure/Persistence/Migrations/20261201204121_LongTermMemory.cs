using System;
using Microsoft.EntityFrameworkCore.Migrations;
using NpgsqlTypes;

#nullable disable

namespace Personalaffe.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class LongTermMemory : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "long_term_memory",
                table: "agent_access",
                type: "text",
                nullable: false,
                defaultValue: "none");

            migrationBuilder.CreateTable(
                name: "memory_entries",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    topic_key = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    body = table.Column<string>(type: "text", nullable: false),
                    tag_text = table.Column<string>(type: "text", nullable: false),
                    sources = table.Column<string[]>(type: "text[]", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    deleted_by_kind = table.Column<string>(type: "text", nullable: true),
                    deleted_by_id = table.Column<Guid>(type: "uuid", nullable: true),
                    deleted_by_name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    search_vector = table.Column<NpgsqlTsVector>(type: "tsvector", nullable: true, computedColumnSql: "setweight(to_tsvector('simple', regexp_replace(coalesce(topic_key, ''), '[^[:alnum:]]+', ' ', 'g')), 'A') || setweight(to_tsvector('simple', regexp_replace(coalesce(title, ''), '[^[:alnum:]]+', ' ', 'g')), 'A') || setweight(to_tsvector('simple', regexp_replace(coalesce(tag_text, ''), '[^[:alnum:]]+', ' ', 'g')), 'A') || setweight(to_tsvector('simple', coalesce(body, '')), 'B')", stored: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_memory_entries", x => x.id);
                });

            migrationBuilder.InsertData(
                table: "application",
                columns: new[] { "application", "enabled", "updated_at" },
                values: new object[] { "long_term_memory", true, new DateTimeOffset(new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)) });

            migrationBuilder.InsertData(
                table: "dashboard_tile",
                columns: new[] { "tile", "shown", "updated_at" },
                values: new object[] { "long_term_memory", true, new DateTimeOffset(new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)) });

            migrationBuilder.AddCheckConstraint(
                name: "ck_agent_access_long_term_memory",
                table: "agent_access",
                sql: "long_term_memory in ('none', 'read', 'read_write')");

            migrationBuilder.CreateIndex(
                name: "IX_memory_entries_deleted_at",
                table: "memory_entries",
                column: "deleted_at",
                filter: "deleted_at is not null");

            migrationBuilder.CreateIndex(
                name: "ix_memory_entries_search",
                table: "memory_entries",
                column: "search_vector")
                .Annotation("Npgsql:IndexMethod", "gin");

            migrationBuilder.CreateIndex(
                name: "ux_memory_entries_key",
                table: "memory_entries",
                column: "topic_key",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "memory_entries");

            migrationBuilder.DropCheckConstraint(
                name: "ck_agent_access_long_term_memory",
                table: "agent_access");

            migrationBuilder.DeleteData(
                table: "application",
                keyColumn: "application",
                keyValue: "long_term_memory");

            migrationBuilder.DeleteData(
                table: "dashboard_tile",
                keyColumn: "tile",
                keyValue: "long_term_memory");

            migrationBuilder.DropColumn(
                name: "long_term_memory",
                table: "agent_access");
        }
    }
}
