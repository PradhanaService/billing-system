using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using WaterBilling.Data;

#nullable disable

namespace WaterBilling.Data.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261203180000_EmployeeSalaryAdvances")]
public partial class EmployeeSalaryAdvances : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<long>(name: "SalesPersonId", table: "Vouchers", type: "INTEGER", nullable: true);
        migrationBuilder.CreateIndex(name: "IX_Vouchers_SalesPersonId_VoucherDate", table: "Vouchers",
            columns: new[] { "SalesPersonId", "VoucherDate" });
        migrationBuilder.Sql("UPDATE Vouchers SET PartyType = NULL WHERE PartyType IS NOT NULL AND PartyType NOT IN ('Supplier', 'Customer');");
        // If an earlier database already has this ledger as a user-created account, adopt
        // its row as the system ledger. Keeping its Id preserves every existing ledger link.
        migrationBuilder.Sql("UPDATE Accounts SET Type = 'Asset', SystemCode = 'ADVANCE_SALARY', IsSystem = 1, Status = 'Active' " +
            "WHERE NormalizedName = 'ADVANCE SALARY' AND DeletedAtUtc IS NULL AND SystemCode IS NULL;");
        // Otherwise add the ledger after the current highest Id (13 on a fresh database).
        migrationBuilder.Sql("INSERT INTO Accounts (Id, Name, NormalizedName, Type, SystemCode, IsSystem, Status, CreatedAtUtc, UpdatedAtUtc, Version) " +
            "SELECT (SELECT COALESCE(MAX(Id), 12) + 1 FROM Accounts), 'Advance Salary', 'ADVANCE SALARY', 'Asset', 'ADVANCE_SALARY', 1, 'Active', '2026-01-01 00:00:00', '2026-01-01 00:00:00', 1 " +
            "WHERE NOT EXISTS (SELECT 1 FROM Accounts WHERE SystemCode = 'ADVANCE_SALARY') " +
            "AND NOT EXISTS (SELECT 1 FROM Accounts WHERE NormalizedName = 'ADVANCE SALARY' AND DeletedAtUtc IS NULL);");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Keep this ledger on downgrade: ledger entries may already reference it.
        migrationBuilder.DropIndex(name: "IX_Vouchers_SalesPersonId_VoucherDate", table: "Vouchers");
        migrationBuilder.DropColumn(name: "SalesPersonId", table: "Vouchers");
    }
}
