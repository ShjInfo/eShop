using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Identity.API.Data.Migrations
{
    /// <inheritdoc />
    public partial class ManualPasswordResetActivityLog : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.InsertData(
                table: "ActivityLogType",
                columns: new[] { "Id", "Enabled", "Name", "SystemKeyword" },
                values: new object[] { 2, true, "客户密码手工复位", "Customer.PasswordReset" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DeleteData(
                table: "ActivityLogType",
                keyColumn: "Id",
                keyValue: 2);
        }
    }
}
