using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TicketUp.Payments.Migrations
{
    /// <inheritdoc />
    public partial class ProviderReceipts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "sent_at_utc",
                schema: "payments",
                table: "refunds",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "receipt",
                schema: "payments",
                table: "payments",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "sent_at_utc",
                schema: "payments",
                table: "refunds");

            migrationBuilder.DropColumn(
                name: "receipt",
                schema: "payments",
                table: "payments");
        }
    }
}
