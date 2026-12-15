using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ClinicBooking.Migrations
{
    /// <inheritdoc />
    public partial class AddFamilyMembersAndWaitlist : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "GuardianUserId",
                table: "Patients",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Relationship",
                table: "Patients",
                type: "TEXT",
                maxLength: 40,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "WaitlistEntries",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    PatientId = table.Column<int>(type: "INTEGER", nullable: false),
                    DoctorId = table.Column<int>(type: "INTEGER", nullable: false),
                    ClinicServiceId = table.Column<int>(type: "INTEGER", nullable: false),
                    PreferredDate = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    Reason = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    Status = table.Column<int>(type: "INTEGER", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    LastNotifiedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    NotificationCount = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WaitlistEntries", x => x.Id);
                    table.ForeignKey(
                        name: "FK_WaitlistEntries_ClinicServices_ClinicServiceId",
                        column: x => x.ClinicServiceId,
                        principalTable: "ClinicServices",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_WaitlistEntries_Doctors_DoctorId",
                        column: x => x.DoctorId,
                        principalTable: "Doctors",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_WaitlistEntries_Patients_PatientId",
                        column: x => x.PatientId,
                        principalTable: "Patients",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.UpdateData(
                table: "Patients",
                keyColumn: "Id",
                keyValue: 1,
                columns: new[] { "GuardianUserId", "Relationship" },
                values: new object[] { null, null });

            migrationBuilder.UpdateData(
                table: "Patients",
                keyColumn: "Id",
                keyValue: 2,
                columns: new[] { "GuardianUserId", "Relationship" },
                values: new object[] { null, null });

            migrationBuilder.UpdateData(
                table: "Patients",
                keyColumn: "Id",
                keyValue: 3,
                columns: new[] { "GuardianUserId", "Relationship" },
                values: new object[] { null, null });

            migrationBuilder.UpdateData(
                table: "Patients",
                keyColumn: "Id",
                keyValue: 4,
                columns: new[] { "GuardianUserId", "Relationship" },
                values: new object[] { null, null });

            migrationBuilder.UpdateData(
                table: "Patients",
                keyColumn: "Id",
                keyValue: 5,
                columns: new[] { "GuardianUserId", "Relationship" },
                values: new object[] { null, null });

            migrationBuilder.CreateIndex(
                name: "IX_Patients_GuardianUserId",
                table: "Patients",
                column: "GuardianUserId");

            migrationBuilder.CreateIndex(
                name: "IX_WaitlistEntries_ClinicServiceId",
                table: "WaitlistEntries",
                column: "ClinicServiceId");

            migrationBuilder.CreateIndex(
                name: "IX_WaitlistEntries_DoctorId_PreferredDate_Status",
                table: "WaitlistEntries",
                columns: new[] { "DoctorId", "PreferredDate", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_WaitlistEntries_PatientId_PreferredDate_Status",
                table: "WaitlistEntries",
                columns: new[] { "PatientId", "PreferredDate", "Status" });

            migrationBuilder.AddForeignKey(
                name: "FK_Patients_AspNetUsers_GuardianUserId",
                table: "Patients",
                column: "GuardianUserId",
                principalTable: "AspNetUsers",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Patients_AspNetUsers_GuardianUserId",
                table: "Patients");

            migrationBuilder.DropTable(
                name: "WaitlistEntries");

            migrationBuilder.DropIndex(
                name: "IX_Patients_GuardianUserId",
                table: "Patients");

            migrationBuilder.DropColumn(
                name: "GuardianUserId",
                table: "Patients");

            migrationBuilder.DropColumn(
                name: "Relationship",
                table: "Patients");
        }
    }
}
