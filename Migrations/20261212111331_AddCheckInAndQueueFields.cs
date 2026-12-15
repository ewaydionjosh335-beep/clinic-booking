using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ClinicBooking.Migrations
{
    /// <inheritdoc />
    public partial class AddCheckInAndQueueFields : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "ArrivedAtUtc",
                table: "Appointments",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ConsultationStartedAtUtc",
                table: "Appointments",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "NextInLineNotifiedAtUtc",
                table: "Appointments",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "QueueDate",
                table: "Appointments",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "QueueNumber",
                table: "Appointments",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Appointments_DoctorId_QueueDate_QueueNumber",
                table: "Appointments",
                columns: new[] { "DoctorId", "QueueDate", "QueueNumber" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Appointments_Status_StartTime",
                table: "Appointments",
                columns: new[] { "Status", "StartTime" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Appointments_DoctorId_QueueDate_QueueNumber",
                table: "Appointments");

            migrationBuilder.DropIndex(
                name: "IX_Appointments_Status_StartTime",
                table: "Appointments");

            migrationBuilder.DropColumn(
                name: "ArrivedAtUtc",
                table: "Appointments");

            migrationBuilder.DropColumn(
                name: "ConsultationStartedAtUtc",
                table: "Appointments");

            migrationBuilder.DropColumn(
                name: "NextInLineNotifiedAtUtc",
                table: "Appointments");

            migrationBuilder.DropColumn(
                name: "QueueDate",
                table: "Appointments");

            migrationBuilder.DropColumn(
                name: "QueueNumber",
                table: "Appointments");
        }
    }
}
