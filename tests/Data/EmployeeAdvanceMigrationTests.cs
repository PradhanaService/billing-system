using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Time.Testing;
using WaterBilling.Data;
using WaterBilling.Data.Entities;

namespace WaterBilling.Tests.Data;

public class EmployeeAdvanceMigrationTests : IDisposable
{
    private readonly SqliteConnection _connection = new("Data Source=:memory:");

    public EmployeeAdvanceMigrationTests() => _connection.Open();

    private AppDbContext Context() => new(
        new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options,
        new FakeTimeProvider());

    [Fact]
    public async Task FR_TXN_14_Upgrade_Reuses_Existing_Advance_Salary_Ledger_Without_Changing_Its_Id()
    {
        using (var db = Context())
        {
            db.GetService<IMigrator>().Migrate("20261128165540_ReceiptAllocationFromAdvance");
            db.Database.ExecuteSqlRaw(
                "INSERT INTO Accounts (Id, Name, NormalizedName, Type, IsSystem, Status, CreatedAtUtc, UpdatedAtUtc, Version) " +
                "VALUES (99, 'Advance Salary', 'ADVANCE SALARY', 'Expense', 0, 'Active', '2026-01-01 00:00:00', '2026-01-01 00:00:00', 1);");
        }

        using (var db = Context()) db.Database.Migrate();

        using var verify = Context();
        var account = await verify.Accounts.IgnoreQueryFilters().SingleAsync(a => a.SystemCode == "ADVANCE_SALARY");
        Assert.Equal(99, account.Id);
        Assert.Equal("Advance Salary", account.Name);
        Assert.Equal(AccountType.Asset, account.Type);
        Assert.True(account.IsSystem);
        Assert.Single(await verify.Accounts.IgnoreQueryFilters().Where(a => a.NormalizedName == "ADVANCE SALARY").ToListAsync());
    }

    [Fact]
    public async Task FR_TXN_14_Upgrade_Clears_Legacy_Employee_PartyType_So_Receipt_History_Loads()
    {
        using (var db = Context())
        {
            db.GetService<IMigrator>().Migrate("20261128165540_ReceiptAllocationFromAdvance");
            db.Users.Add(new User { UserName = "admin", NormalizedUserName = "ADMIN", PasswordHash = "hash", Role = UserRole.Admin, FullName = "Admin", SecurityStamp = "stamp" });
            db.SaveChanges();
            db.Database.ExecuteSqlRaw(
                "INSERT INTO Vouchers (Id, Type, Number, DisplayNo, VoucherDate, ValueDate, PartyType, Mode, PayTo, AmountPaise, Status, CreatedByUserId, CreatedAtUtc, Version) " +
                "VALUES (1, 'Receipt', 1, 'RV-1', '2026-12-04', '2026-12-04', 'Employee', 'Cash', 'Employee', 20000, 'Posted', 1, '2026-12-04 00:00:00', 1);");
        }

        using (var db = Context()) db.Database.Migrate();

        using var verify = Context();
        var v = await verify.Vouchers.SingleAsync(x => x.Id == 1);
        Assert.Null(v.PartyType);
    }

    public void Dispose() => _connection.Dispose();
}
