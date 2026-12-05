using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using WaterBilling.Data;

#nullable disable

namespace WaterBilling.Data.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261204111500_DefaultEmployee")]
public partial class DefaultEmployee : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            "INSERT INTO SalesPersons (Name, NormalizedName, Status, CreatedAtUtc, UpdatedAtUtc, Version) " +
            "SELECT 'Employee', 'EMPLOYEE', 'Active', '2026-01-01 00:00:00', '2026-01-01 00:00:00', 1 " +
            "WHERE NOT EXISTS (SELECT 1 FROM SalesPersons WHERE NormalizedName = 'EMPLOYEE');");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Keep the employee row on downgrade because vouchers may reference it.
    }
}
