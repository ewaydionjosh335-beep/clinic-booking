using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ClinicBooking.Migrations
{
    /// <inheritdoc />
    public partial class AddDoctorProfileFields : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "AcceptingNewPatients",
                table: "Doctors",
                type: "INTEGER",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<string>(
                name: "Bio",
                table: "Doctors",
                type: "TEXT",
                maxLength: 600,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "ConsultationFeePhp",
                table: "Doctors",
                type: "TEXT",
                precision: 10,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LanguagesSpoken",
                table: "Doctors",
                type: "TEXT",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PhotoPath",
                table: "Doctors",
                type: "TEXT",
                maxLength: 260,
                nullable: true);

            migrationBuilder.UpdateData(
                table: "Doctors",
                keyColumn: "Id",
                keyValue: 1,
                columns: new[] { "AcceptingNewPatients", "Bio", "ConsultationFeePhp", "LanguagesSpoken", "PhotoPath" },
                values: new object[] { true, null, null, null, null });

            migrationBuilder.UpdateData(
                table: "Doctors",
                keyColumn: "Id",
                keyValue: 2,
                columns: new[] { "AcceptingNewPatients", "Bio", "ConsultationFeePhp", "LanguagesSpoken", "PhotoPath" },
                values: new object[] { true, null, null, null, null });

            migrationBuilder.UpdateData(
                table: "Doctors",
                keyColumn: "Id",
                keyValue: 3,
                columns: new[] { "AcceptingNewPatients", "Bio", "ConsultationFeePhp", "LanguagesSpoken", "PhotoPath" },
                values: new object[] { true, null, null, null, null });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "AcceptingNewPatients",
                table: "Doctors");

            migrationBuilder.DropColumn(
                name: "Bio",
                table: "Doctors");

            migrationBuilder.DropColumn(
                name: "ConsultationFeePhp",
                table: "Doctors");

            migrationBuilder.DropColumn(
                name: "LanguagesSpoken",
                table: "Doctors");

            migrationBuilder.DropColumn(
                name: "PhotoPath",
                table: "Doctors");
        }
    }
}
