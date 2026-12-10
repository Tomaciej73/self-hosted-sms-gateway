using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmsGateway.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ProviderApiKeyAndStandaloneTests : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ApiKeyPreview",
                table: "SmsProviders",
                type: "TEXT",
                maxLength: 10,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ProtectedApiKey",
                table: "SmsProviders",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "IsStandaloneTest",
                table: "SmsMessages",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ApiKeyPreview",
                table: "SmsProviders");

            migrationBuilder.DropColumn(
                name: "ProtectedApiKey",
                table: "SmsProviders");

            migrationBuilder.DropColumn(
                name: "IsStandaloneTest",
                table: "SmsMessages");
        }
    }
}
