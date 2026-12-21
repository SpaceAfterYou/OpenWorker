using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenWorker.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Echelon : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "EchelonExperience",
                table: "Accounts",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<byte>(
                name: "EchelonLevel",
                table: "Accounts",
                type: "smallint",
                nullable: false,
                defaultValue: (byte)0);

            migrationBuilder.AddCheckConstraint(
                name: "CK_Accounts_Echelon",
                table: "Accounts",
                sql: "\"EchelonExperience\" >= 0");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_Accounts_Echelon",
                table: "Accounts");

            migrationBuilder.DropColumn(
                name: "EchelonExperience",
                table: "Accounts");

            migrationBuilder.DropColumn(
                name: "EchelonLevel",
                table: "Accounts");
        }
    }
}
