using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GlassOnTheStreet.Web.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddCityAndStPaulSync : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "StPaulFeedLastEditedAt",
                table: "SyncStatuses",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "StPaulLastSyncedAt",
                table: "SyncStatuses",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "City",
                table: "MpdIncidents",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateIndex(
                name: "IX_MpdIncidents_City_OccurredDate",
                table: "MpdIncidents",
                columns: new[] { "City", "OccurredDate" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_MpdIncidents_City_OccurredDate",
                table: "MpdIncidents");

            migrationBuilder.DropColumn(
                name: "StPaulFeedLastEditedAt",
                table: "SyncStatuses");

            migrationBuilder.DropColumn(
                name: "StPaulLastSyncedAt",
                table: "SyncStatuses");

            migrationBuilder.DropColumn(
                name: "City",
                table: "MpdIncidents");
        }
    }
}
