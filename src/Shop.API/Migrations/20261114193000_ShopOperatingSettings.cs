using Microsoft.EntityFrameworkCore.Migrations;

namespace Shop.API.Migrations;

public partial class ShopOperatingSettings : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>("IsOpen", "shops", nullable: false, defaultValue: true);
        migrationBuilder.AddColumn<int>("DeliveryRadiusMeters", "shops", nullable: false, defaultValue: 3000);
        migrationBuilder.AddColumn<bool>("SupportsPickup", "shops", nullable: false, defaultValue: false);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn("IsOpen", "shops");
        migrationBuilder.DropColumn("DeliveryRadiusMeters", "shops");
        migrationBuilder.DropColumn("SupportsPickup", "shops");
    }
}
