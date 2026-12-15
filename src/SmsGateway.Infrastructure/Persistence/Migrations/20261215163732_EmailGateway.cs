using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmsGateway.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class EmailGateway : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "EmailTransports",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    Host = table.Column<string>(type: "TEXT", nullable: false),
                    Port = table.Column<int>(type: "INTEGER", nullable: false),
                    ImplicitTls = table.Column<bool>(type: "INTEGER", nullable: false),
                    Username = table.Column<string>(type: "TEXT", nullable: true),
                    ProtectedPassword = table.Column<string>(type: "TEXT", nullable: true),
                    Enabled = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EmailTransports", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "EmailApplications",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    Login = table.Column<string>(type: "TEXT", nullable: false),
                    Sender = table.Column<string>(type: "TEXT", nullable: false),
                    TransportId = table.Column<Guid>(type: "TEXT", nullable: false),
                    DailyRecipientLimit = table.Column<int>(type: "INTEGER", nullable: false),
                    Enabled = table.Column<bool>(type: "INTEGER", nullable: false),
                    KeyHash = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EmailApplications", x => x.Id);
                    table.ForeignKey(
                        name: "FK_EmailApplications_EmailTransports_TransportId",
                        column: x => x.TransportId,
                        principalTable: "EmailTransports",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "EmailMessages",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    ApplicationId = table.Column<Guid>(type: "TEXT", nullable: false),
                    TransportId = table.Column<Guid>(type: "TEXT", nullable: false),
                    RecipientCount = table.Column<int>(type: "INTEGER", nullable: false),
                    ProtectedPayload = table.Column<byte[]>(type: "BLOB", nullable: true),
                    State = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    EnqueuedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    ExpiresAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    NextAttemptAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    LeaseUntil = table.Column<DateTime>(type: "TEXT", nullable: true),
                    Attempts = table.Column<int>(type: "INTEGER", nullable: false),
                    ResultCode = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EmailMessages", x => x.Id);
                    table.ForeignKey(
                        name: "FK_EmailMessages_EmailApplications_ApplicationId",
                        column: x => x.ApplicationId,
                        principalTable: "EmailApplications",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_EmailMessages_EmailTransports_TransportId",
                        column: x => x.TransportId,
                        principalTable: "EmailTransports",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_EmailApplications_Login",
                table: "EmailApplications",
                column: "Login",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_EmailApplications_TransportId",
                table: "EmailApplications",
                column: "TransportId");

            migrationBuilder.CreateIndex(
                name: "IX_EmailMessages_ApplicationId_EnqueuedAt",
                table: "EmailMessages",
                columns: new[] { "ApplicationId", "EnqueuedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_EmailMessages_EnqueuedAt",
                table: "EmailMessages",
                column: "EnqueuedAt");

            migrationBuilder.CreateIndex(
                name: "IX_EmailMessages_State_NextAttemptAt",
                table: "EmailMessages",
                columns: new[] { "State", "NextAttemptAt" });

            migrationBuilder.CreateIndex(
                name: "IX_EmailMessages_TransportId",
                table: "EmailMessages",
                column: "TransportId");

            migrationBuilder.CreateIndex(
                name: "IX_EmailTransports_Name",
                table: "EmailTransports",
                column: "Name",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "EmailMessages");

            migrationBuilder.DropTable(
                name: "EmailApplications");

            migrationBuilder.DropTable(
                name: "EmailTransports");
        }
    }
}
