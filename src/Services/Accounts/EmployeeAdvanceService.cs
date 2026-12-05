using Microsoft.EntityFrameworkCore;
using WaterBilling.Data;
using WaterBilling.Data.Entities;
using WaterBilling.Services.Security;

namespace WaterBilling.Services.Accounts;

public sealed record EmployeeAdvanceBalance(long EmployeeId, string EmployeeName, long BalancePaise);
public sealed record EmployeeAdvanceLog(DateOnly Date, string VoucherNo, string Action, string Mode, long AmountPaise,
    long BalanceAfterPaise, VoucherStatus Status, string? CancelReason);

// Reads employee salary advances from their dedicated, permanent ledger account.
public class EmployeeAdvanceService(IDbContextFactory<AppDbContext> dbFactory, ICurrentUser currentUser)
{
    public async Task<IReadOnlyList<(long Id, string Name)>> ActiveEmployeesAsync()
    {
        await currentUser.RequireAsync(Permission.ReceiptCreate);
        await using var db = await dbFactory.CreateDbContextAsync();
        var rows = await db.SalesPersons.Where(p => p.Status == RecordStatus.Active && p.NormalizedName == "EMPLOYEE").OrderBy(p => p.Name)
            .Select(p => new { p.Id, p.Name }).ToListAsync();
        return rows.Select(p => (p.Id, p.Name)).ToList();
    }

    public async Task<long> GetBalanceAsync()
    {
        await currentUser.RequireAsync(Permission.DashboardView);
        await using var db = await dbFactory.CreateDbContextAsync();
        return await db.LedgerEntries.Where(e => e.AccountId == SystemAccounts.AdvanceSalary)
            .SumAsync(e => (long?)(e.DebitPaise - e.CreditPaise)) ?? 0;
    }

    public async Task<long> EmployeeBalanceAsync(long employeeId)
    {
        await currentUser.RequireAsync(Permission.PaymentCreate);
        await using var db = await dbFactory.CreateDbContextAsync();
        return await db.LedgerEntries.Where(e => e.AccountId == SystemAccounts.AdvanceSalary)
            .SumAsync(e => (long?)(e.DebitPaise - e.CreditPaise)) ?? 0;
    }

    public async Task<IReadOnlyList<EmployeeAdvanceBalance>> EmployeesWithBalanceAsync()
    {
        await currentUser.RequireAsync(Permission.DashboardView);
        await using var db = await dbFactory.CreateDbContextAsync();
        var employee = await db.SalesPersons.IgnoreQueryFilters().Where(p => p.NormalizedName == "EMPLOYEE")
            .OrderBy(p => p.Id).Select(p => new { p.Id, p.Name }).FirstOrDefaultAsync();
        if (employee is null) return [];
        var balance = await db.LedgerEntries.Where(e => e.AccountId == SystemAccounts.AdvanceSalary)
            .SumAsync(e => (long?)(e.DebitPaise - e.CreditPaise)) ?? 0;
        return balance == 0 ? [] : [new EmployeeAdvanceBalance(employee.Id, employee.Name, balance)];
    }

    // Each row comes from a posted ledger voucher; reversals remain visible as separate rows.
    public async Task<IReadOnlyList<EmployeeAdvanceLog>> HistoryAsync(long employeeId)
    {
        await currentUser.RequireAsync(Permission.DashboardView);
        await using var db = await dbFactory.CreateDbContextAsync();
        // Read the permanent ledger entries first. Some older advance postings may not have a
        // usable voucher header after prior migrations; an inner join would silently hide those
        // entries even though they still contribute to the outstanding balance.
        var lines = await db.LedgerEntries.Where(e => e.AccountId == SystemAccounts.AdvanceSalary)
            .OrderBy(e => e.PostingSeq).ToListAsync();
        if (lines.Count == 0) return [];
        var voucherIds = lines.Select(e => e.VoucherId).Distinct().ToArray();
        var vouchers = await db.Vouchers.Where(v => voucherIds.Contains(v.Id)).ToDictionaryAsync(v => v.Id);
        var balance = 0L;
        var result = new List<EmployeeAdvanceLog>();
        foreach (var group in lines.GroupBy(e => e.VoucherId))
        {
            var first = group.First();
            var delta = group.Sum(e => e.DebitPaise - e.CreditPaise);
            balance += delta;
            vouchers.TryGetValue(group.Key, out var voucher);
            result.Add(new EmployeeAdvanceLog(voucher?.VoucherDate ?? first.EntryDate,
                voucher?.DisplayNo ?? first.ReferenceNo,
                voucher?.Type == VoucherType.Reversal ? "Reversal" : delta >= 0 ? "Advance paid" : "Repayment received",
                voucher?.Mode?.ToString() ?? "—", Math.Abs(delta), balance,
                voucher?.Status ?? VoucherStatus.Posted, voucher?.CancelReason));
        }
        return result.AsEnumerable().Reverse().ToList();
    }
}
