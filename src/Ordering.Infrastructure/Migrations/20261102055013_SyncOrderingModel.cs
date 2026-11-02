using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ordering.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class SyncOrderingModel : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<string>(
                name: "Description",
                schema: "ordering",
                table: "orders",
                type: "text",
                nullable: false,
                defaultValue: "",
                oldClrType: typeof(string),
                oldType: "text",
                oldNullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "PictureUrl",
                schema: "ordering",
                table: "orderItems",
                type: "text",
                nullable: false,
                defaultValue: "",
                oldClrType: typeof(string),
                oldType: "text",
                oldNullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AttributesJson",
                schema: "ordering",
                table: "orderItems",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CombinationJson",
                schema: "ordering",
                table: "orderItems",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PriceSnapshotJson",
                schema: "ordering",
                table: "orderItems",
                type: "text",
                nullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "Name",
                schema: "ordering",
                table: "buyers",
                type: "text",
                nullable: false,
                defaultValue: "",
                oldClrType: typeof(string),
                oldType: "text",
                oldNullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "AttributesJson",
                schema: "ordering",
                table: "orderItems");

            migrationBuilder.DropColumn(
                name: "CombinationJson",
                schema: "ordering",
                table: "orderItems");

            migrationBuilder.DropColumn(
                name: "PriceSnapshotJson",
                schema: "ordering",
                table: "orderItems");

            migrationBuilder.AlterColumn<string>(
                name: "Description",
                schema: "ordering",
                table: "orders",
                type: "text",
                nullable: true,
                oldClrType: typeof(string),
                oldType: "text");

            migrationBuilder.AlterColumn<string>(
                name: "PictureUrl",
                schema: "ordering",
                table: "orderItems",
                type: "text",
                nullable: true,
                oldClrType: typeof(string),
                oldType: "text");

            migrationBuilder.AlterColumn<string>(
                name: "Name",
                schema: "ordering",
                table: "buyers",
                type: "text",
                nullable: true,
                oldClrType: typeof(string),
                oldType: "text");
        }
    }
}
