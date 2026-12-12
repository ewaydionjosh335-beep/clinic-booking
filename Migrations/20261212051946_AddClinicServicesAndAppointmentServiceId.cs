using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace ClinicBooking.Migrations
{
    /// <inheritdoc />
    public partial class AddClinicServicesAndAppointmentServiceId : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "ClinicServiceId",
                table: "Appointments",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ClinicServices",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    DurationMinutes = table.Column<int>(type: "INTEGER", nullable: false),
                    IsActive = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ClinicServices", x => x.Id);
                });

            migrationBuilder.InsertData(
                table: "ClinicServices",
                columns: new[] { "Id", "DurationMinutes", "IsActive", "Name" },
                values: new object[,]
                {
                    { 1, 30, true, "General Consultation" },
                    { 2, 15, true, "Follow-up Visit" },
                    { 3, 45, true, "Physical Examination" },
                    { 4, 60, true, "Specialist Consultation" }
                });

            migrationBuilder.CreateIndex(
                name: "IX_Appointments_ClinicServiceId",
                table: "Appointments",
                column: "ClinicServiceId");

            migrationBuilder.CreateIndex(
                name: "IX_ClinicServices_Name",
                table: "ClinicServices",
                column: "Name",
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_Appointments_ClinicServices_ClinicServiceId",
                table: "Appointments",
                column: "ClinicServiceId",
                principalTable: "ClinicServices",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Appointments_ClinicServices_ClinicServiceId",
                table: "Appointments");

            migrationBuilder.DropTable(
                name: "ClinicServices");

            migrationBuilder.DropIndex(
                name: "IX_Appointments_ClinicServiceId",
                table: "Appointments");

            migrationBuilder.DropColumn(
                name: "ClinicServiceId",
                table: "Appointments");
        }
    }
}
