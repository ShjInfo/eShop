using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Ordering.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class RecurringPaymentDomain : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "recurring_payment_history",
                schema: "ordering",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    RecurringPaymentId = table.Column<long>(type: "bigint", nullable: false),
                    OrderGroupKey = table.Column<Guid>(type: "uuid", nullable: false),
                    ShopOrderKey = table.Column<Guid>(type: "uuid", nullable: false),
                    PaymentAttemptKey = table.Column<Guid>(type: "uuid", nullable: false),
                    CycleNumber = table.Column<int>(type: "integer", nullable: false),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    ErrorMessage = table.Column<string>(type: "text", nullable: true),
                    CreatedOnUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CompletedOnUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_recurring_payment_history", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "recurring_payment_plans",
                schema: "ordering",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    RecurringPaymentKey = table.Column<Guid>(type: "uuid", nullable: false),
                    CustomerId = table.Column<Guid>(type: "uuid", nullable: false),
                    InitialOrderGroupKey = table.Column<Guid>(type: "uuid", nullable: false),
                    InitialShopOrderKey = table.Column<Guid>(type: "uuid", nullable: false),
                    CycleLength = table.Column<int>(type: "integer", nullable: false),
                    CyclePeriod = table.Column<int>(type: "integer", nullable: false),
                    TotalCycles = table.Column<int>(type: "integer", nullable: false),
                    CompletedCycles = table.Column<int>(type: "integer", nullable: false),
                    NextRunAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    StartDateUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    LastError = table.Column<string>(type: "text", nullable: true),
                    CreatedOnUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedOnUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_recurring_payment_plans", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_recurring_payment_history_RecurringPaymentId_CycleNumber",
                schema: "ordering",
                table: "recurring_payment_history",
                columns: new[] { "RecurringPaymentId", "CycleNumber" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "recurring_payment_history",
                schema: "ordering");

            migrationBuilder.DropTable(
                name: "recurring_payment_plans",
                schema: "ordering");
        }
    }
}
