using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace eShop.Identity.API.Data.Migrations
{
    /// <inheritdoc />
    public partial class PhoneContactDiscovery : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "AllowPhoneDiscovery",
                table: "AspNetUsers",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "ContactDiscoveryBudgetCount",
                table: "AspNetUsers",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTime>(
                name: "ContactDiscoveryBudgetDate",
                table: "AspNetUsers",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ContactDiscoveryConsentVersion",
                table: "AspNetUsers",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTime>(
                name: "ContactDiscoveryLastRun",
                table: "AspNetUsers",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ContactDiscoveryVisibilityVersion",
                table: "AspNetUsers",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "DiscoverContacts",
                table: "AspNetUsers",
                type: "boolean",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "AllowPhoneDiscovery",
                table: "AspNetUsers");

            migrationBuilder.DropColumn(
                name: "ContactDiscoveryBudgetCount",
                table: "AspNetUsers");

            migrationBuilder.DropColumn(
                name: "ContactDiscoveryBudgetDate",
                table: "AspNetUsers");

            migrationBuilder.DropColumn(
                name: "ContactDiscoveryConsentVersion",
                table: "AspNetUsers");

            migrationBuilder.DropColumn(
                name: "ContactDiscoveryLastRun",
                table: "AspNetUsers");

            migrationBuilder.DropColumn(
                name: "ContactDiscoveryVisibilityVersion",
                table: "AspNetUsers");

            migrationBuilder.DropColumn(
                name: "DiscoverContacts",
                table: "AspNetUsers");
        }
    }
}
