using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmsGateway.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class EmailPanelSettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "TrustedAuthority",
                table: "EmailTransports",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "EmailSettings",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Enabled = table.Column<bool>(type: "INTEGER", nullable: false),
                    Hostname = table.Column<string>(type: "TEXT", maxLength: 253, nullable: false),
                    DailyRecipientLimit = table.Column<int>(type: "INTEGER", nullable: false),
                    ListenerRevision = table.Column<Guid>(type: "TEXT", nullable: false),
                    PublicAuthority = table.Column<string>(type: "TEXT", nullable: true),
                    ProtectedAuthority = table.Column<byte[]>(type: "BLOB", nullable: true),
                    AuthorityExpiresAt = table.Column<DateTime>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EmailSettings", x => x.Id);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "EmailSettings");

            migrationBuilder.DropColumn(
                name: "TrustedAuthority",
                table: "EmailTransports");
        }
    }
}
