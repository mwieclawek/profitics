using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Profitics.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddKsefBackfillAndPolling : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "CompletedChunks",
                table: "KsefSyncLogs",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTime>(
                name: "CurrentChunkFromUtc",
                table: "KsefSyncLogs",
                type: "datetime2(3)",
                precision: 3,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "CurrentChunkToUtc",
                table: "KsefSyncLogs",
                type: "datetime2(3)",
                precision: 3,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "FailedCount",
                table: "KsefSyncLogs",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTime>(
                name: "LastCompletedChunkEndUtc",
                table: "KsefSyncLogs",
                type: "datetime2(3)",
                precision: 3,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "Mode",
                table: "KsefSyncLogs",
                type: "int",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddColumn<DateTime>(
                name: "RequestedFromUtc",
                table: "KsefSyncLogs",
                type: "datetime2(3)",
                precision: 3,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "RequestedToUtc",
                table: "KsefSyncLogs",
                type: "datetime2(3)",
                precision: 3,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ResumeAttemptCount",
                table: "KsefSyncLogs",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "TotalChunks",
                table: "KsefSyncLogs",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTime>(
                name: "UpdatedAtUtc",
                table: "KsefSyncLogs",
                type: "datetime2(3)",
                precision: 3,
                nullable: false,
                defaultValue: new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified));

            migrationBuilder.AddColumn<DateTime>(
                name: "LastSyncedKsefTimestampUtc",
                table: "KsefConfigurations",
                type: "datetime2(3)",
                precision: 3,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_KsefSyncLogs_Status_UpdatedAtUtc",
                table: "KsefSyncLogs",
                columns: new[] { "Status", "UpdatedAtUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_KsefSyncLogs_Status_UpdatedAtUtc",
                table: "KsefSyncLogs");

            migrationBuilder.DropColumn(
                name: "CompletedChunks",
                table: "KsefSyncLogs");

            migrationBuilder.DropColumn(
                name: "CurrentChunkFromUtc",
                table: "KsefSyncLogs");

            migrationBuilder.DropColumn(
                name: "CurrentChunkToUtc",
                table: "KsefSyncLogs");

            migrationBuilder.DropColumn(
                name: "FailedCount",
                table: "KsefSyncLogs");

            migrationBuilder.DropColumn(
                name: "LastCompletedChunkEndUtc",
                table: "KsefSyncLogs");

            migrationBuilder.DropColumn(
                name: "Mode",
                table: "KsefSyncLogs");

            migrationBuilder.DropColumn(
                name: "RequestedFromUtc",
                table: "KsefSyncLogs");

            migrationBuilder.DropColumn(
                name: "RequestedToUtc",
                table: "KsefSyncLogs");

            migrationBuilder.DropColumn(
                name: "ResumeAttemptCount",
                table: "KsefSyncLogs");

            migrationBuilder.DropColumn(
                name: "TotalChunks",
                table: "KsefSyncLogs");

            migrationBuilder.DropColumn(
                name: "UpdatedAtUtc",
                table: "KsefSyncLogs");

            migrationBuilder.DropColumn(
                name: "LastSyncedKsefTimestampUtc",
                table: "KsefConfigurations");
        }
    }
}
