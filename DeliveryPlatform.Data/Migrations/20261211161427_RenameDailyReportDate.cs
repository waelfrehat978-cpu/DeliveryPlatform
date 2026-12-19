using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DeliveryPlatform.Data.Migrations
{
    /// <inheritdoc />
    public partial class RenameDailyReportDate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.RenameColumn(
                name: "ReportDateUtc",
                table: "DailyReport",
                newName: "ReportDate");

            migrationBuilder.RenameIndex(
                name: "IX_DailyReport_StoreId_ReportDateUtc",
                table: "DailyReport",
                newName: "IX_DailyReport_StoreId_ReportDate");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.RenameColumn(
                name: "ReportDate",
                table: "DailyReport",
                newName: "ReportDateUtc");

            migrationBuilder.RenameIndex(
                name: "IX_DailyReport_StoreId_ReportDate",
                table: "DailyReport",
                newName: "IX_DailyReport_StoreId_ReportDateUtc");
        }
    }
}
