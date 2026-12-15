using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ClinicBooking.Migrations
{
    /// <inheritdoc />
    public partial class AddPackagesAndMemberships : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "PackageSessionState",
                table: "Appointments",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "PatientPackageId",
                table: "Appointments",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "PackageTemplates",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Name = table.Column<string>(type: "TEXT", maxLength: 120, nullable: false),
                    TotalSessions = table.Column<int>(type: "INTEGER", nullable: false),
                    ValidityDays = table.Column<int>(type: "INTEGER", nullable: false),
                    IsActive = table.Column<bool>(type: "INTEGER", nullable: false, defaultValue: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PackageTemplates", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "PackageTemplateServices",
                columns: table => new
                {
                    PackageTemplateId = table.Column<int>(type: "INTEGER", nullable: false),
                    ClinicServiceId = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PackageTemplateServices", x => new { x.PackageTemplateId, x.ClinicServiceId });
                    table.ForeignKey(
                        name: "FK_PackageTemplateServices_ClinicServices_ClinicServiceId",
                        column: x => x.ClinicServiceId,
                        principalTable: "ClinicServices",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PackageTemplateServices_PackageTemplates_PackageTemplateId",
                        column: x => x.PackageTemplateId,
                        principalTable: "PackageTemplates",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "PatientPackages",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    PackageTemplateId = table.Column<int>(type: "INTEGER", nullable: false),
                    PatientId = table.Column<int>(type: "INTEGER", nullable: false),
                    PackageName = table.Column<string>(type: "TEXT", maxLength: 120, nullable: false),
                    TotalSessions = table.Column<int>(type: "INTEGER", nullable: false),
                    ReservedSessions = table.Column<int>(type: "INTEGER", nullable: false),
                    ConsumedSessions = table.Column<int>(type: "INTEGER", nullable: false),
                    AssignedDate = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    ExpiresOn = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    AssignedBy = table.Column<string>(type: "TEXT", maxLength: 256, nullable: false),
                    AssignedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    IsCancelled = table.Column<bool>(type: "INTEGER", nullable: false),
                    CancellationReason = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    CancelledBy = table.Column<string>(type: "TEXT", maxLength: 256, nullable: true),
                    CancelledAtUtc = table.Column<DateTime>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PatientPackages", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PatientPackages_PackageTemplates_PackageTemplateId",
                        column: x => x.PackageTemplateId,
                        principalTable: "PackageTemplates",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PatientPackages_Patients_PatientId",
                        column: x => x.PatientId,
                        principalTable: "Patients",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Appointments_PatientPackageId",
                table: "Appointments",
                column: "PatientPackageId");

            migrationBuilder.CreateIndex(
                name: "IX_PackageTemplates_Name",
                table: "PackageTemplates",
                column: "Name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PackageTemplateServices_ClinicServiceId",
                table: "PackageTemplateServices",
                column: "ClinicServiceId");

            migrationBuilder.CreateIndex(
                name: "IX_PatientPackages_PackageTemplateId",
                table: "PatientPackages",
                column: "PackageTemplateId");

            migrationBuilder.CreateIndex(
                name: "IX_PatientPackages_PatientId_IsCancelled_ExpiresOn",
                table: "PatientPackages",
                columns: new[] { "PatientId", "IsCancelled", "ExpiresOn" });

            migrationBuilder.AddForeignKey(
                name: "FK_Appointments_PatientPackages_PatientPackageId",
                table: "Appointments",
                column: "PatientPackageId",
                principalTable: "PatientPackages",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Appointments_PatientPackages_PatientPackageId",
                table: "Appointments");

            migrationBuilder.DropTable(
                name: "PackageTemplateServices");

            migrationBuilder.DropTable(
                name: "PatientPackages");

            migrationBuilder.DropTable(
                name: "PackageTemplates");

            migrationBuilder.DropIndex(
                name: "IX_Appointments_PatientPackageId",
                table: "Appointments");

            migrationBuilder.DropColumn(
                name: "PackageSessionState",
                table: "Appointments");

            migrationBuilder.DropColumn(
                name: "PatientPackageId",
                table: "Appointments");
        }
    }
}
