using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ClinicBooking.Migrations
{
    /// <inheritdoc />
    public partial class AddServiceBookingRules : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "AllowPatientSelfBooking",
                table: "ClinicServices",
                type: "INTEGER",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<int>(
                name: "ApprovalMode",
                table: "ClinicServices",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "Audience",
                table: "ClinicServices",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "MaxActiveBookingsPerPatient",
                table: "ClinicServices",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "MaxAdvanceDaysOverride",
                table: "ClinicServices",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "MinimumNoticeMinutesOverride",
                table: "ClinicServices",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ClinicServiceDoctors",
                columns: table => new
                {
                    ClinicServiceId = table.Column<int>(type: "INTEGER", nullable: false),
                    DoctorId = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ClinicServiceDoctors", x => new { x.ClinicServiceId, x.DoctorId });
                    table.ForeignKey(
                        name: "FK_ClinicServiceDoctors_ClinicServices_ClinicServiceId",
                        column: x => x.ClinicServiceId,
                        principalTable: "ClinicServices",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_ClinicServiceDoctors_Doctors_DoctorId",
                        column: x => x.DoctorId,
                        principalTable: "Doctors",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.UpdateData(
                table: "ClinicServices",
                keyColumn: "Id",
                keyValue: 1,
                columns: new[] { "AllowPatientSelfBooking", "MaxActiveBookingsPerPatient", "MaxAdvanceDaysOverride", "MinimumNoticeMinutesOverride" },
                values: new object[] { true, null, null, null });

            migrationBuilder.UpdateData(
                table: "ClinicServices",
                keyColumn: "Id",
                keyValue: 2,
                columns: new[] { "AllowPatientSelfBooking", "MaxActiveBookingsPerPatient", "MaxAdvanceDaysOverride", "MinimumNoticeMinutesOverride" },
                values: new object[] { true, null, null, null });

            migrationBuilder.UpdateData(
                table: "ClinicServices",
                keyColumn: "Id",
                keyValue: 3,
                columns: new[] { "AllowPatientSelfBooking", "MaxActiveBookingsPerPatient", "MaxAdvanceDaysOverride", "MinimumNoticeMinutesOverride" },
                values: new object[] { true, null, null, null });

            migrationBuilder.UpdateData(
                table: "ClinicServices",
                keyColumn: "Id",
                keyValue: 4,
                columns: new[] { "AllowPatientSelfBooking", "MaxActiveBookingsPerPatient", "MaxAdvanceDaysOverride", "MinimumNoticeMinutesOverride" },
                values: new object[] { true, null, null, null });

            migrationBuilder.CreateIndex(
                name: "IX_ClinicServiceDoctors_DoctorId",
                table: "ClinicServiceDoctors",
                column: "DoctorId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ClinicServiceDoctors");

            migrationBuilder.DropColumn(
                name: "AllowPatientSelfBooking",
                table: "ClinicServices");

            migrationBuilder.DropColumn(
                name: "ApprovalMode",
                table: "ClinicServices");

            migrationBuilder.DropColumn(
                name: "Audience",
                table: "ClinicServices");

            migrationBuilder.DropColumn(
                name: "MaxActiveBookingsPerPatient",
                table: "ClinicServices");

            migrationBuilder.DropColumn(
                name: "MaxAdvanceDaysOverride",
                table: "ClinicServices");

            migrationBuilder.DropColumn(
                name: "MinimumNoticeMinutesOverride",
                table: "ClinicServices");
        }
    }
}
