using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ClinicBooking.Migrations
{
    /// <inheritdoc />
    public partial class AddAppointmentReminderSentAt : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "ReminderSentAtUtc",
                table: "Appointments",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Appointments_Status_ReminderSentAtUtc_StartTime",
                table: "Appointments",
                columns: new[] { "Status", "ReminderSentAtUtc", "StartTime" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Appointments_Status_ReminderSentAtUtc_StartTime",
                table: "Appointments");

            migrationBuilder.DropColumn(
                name: "ReminderSentAtUtc",
                table: "Appointments");
        }
    }
}
