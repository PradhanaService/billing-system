using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using WaterBilling.Data;
using WaterBilling.Data.Entities;
using WaterBilling.Services.Common;
using WaterBilling.Services.Ledger;
using WaterBilling.Services.Masters;
using WaterBilling.Services.Security;

namespace WaterBilling.Services.Accounts;

// Receipt Voucher form (FR-TXN-01).
public sealed class ReceiptForm
{
    public PartyType PartyType { get; set; } = PartyType.Supplier;
    public bool IsEmployee { get; set; }
    public long SalesPersonId { get; set; }

    public long PartyId { get; set; }

    public PaymentMode Mode { get; set; } = PaymentMode.Cash;

    [Rupees(AllowZero = false)] public decimal Amount { get; set; }

    [StringLength(40)] public string? ReferenceNo { get; set; }
    [StringLength(300)] public string? Narration { get; set; }

    // Final design: the pending invoices this receipt pays (one or more), in full. An amount above their
    // total keeps the rest as an advance (client scenario, Nov 2026). An amount below their total is
    // refused: no part payments (client decision, Nov 2026).
    // Left empty: oldest open invoice first (FR-TXN-09); with nothing pending the whole amount is an
    // advance. The Receipt screen always asks for ticks when invoices are pending.
    public List<long> InvoiceIds { get; set; } = [];
}

// One invoice a receipt pays.
public sealed record AllocationLine(long InvoiceId, string InvoiceNo, DateOnly InvoiceDate, long VehicleId, string VehicleNo,
    long OutstandingBeforePaise, long AllocatedPaise);

public sealed record ReceiptRow(long VoucherId, string DisplayNo, DateOnly Date, PartyType? PartyType, string PartyName,
    PaymentMode Mode, string? ReferenceNo, long AmountPaise, long AllocatedPaise, VoucherStatus Status, string? CancelReason, int Version)
{
    public IReadOnlyList<string> InvoicesPaid { get; init; } = [];   // "Invoices paid" column
    public bool IsEmployee { get; init; }
}

// One unpaid invoice offered in the Receipt's "Pending invoices" list.
public sealed record PendingInvoice(long Id, string DisplayNo, DateOnly Date, string VehicleCode, string VehicleNo, long DuePaise);

public sealed record ReceiptFilter(DateOnly From, DateOnly To, PartyType? PartyType = null, long? PartyId = null,
    PaymentMode? Mode = null, VoucherStatus? Status = null);

public class ReceiptService(IDbContextFactory<AppDbContext> dbFactory, ICurrentUser currentUser, TimeProvider clock, LedgerPoster poster)
{
    // FR-TXN-07: the party's balance now. The screen shows "after" as now minus the amount typed.
    public async Task<long> PartyBalanceAsync(PartyType type, long partyId)
    {
        await currentUser.RequireAsync(Permission.ReceiptCreate);
        await using var db = await dbFactory.CreateDbContextAsync();
        return await LedgerQueries.PartyBalanceAsync(db, type, partyId);
    }

    // The number the next receipt will get, shown before saving.
    public async Task<string> PeekNextNumberAsync()
    {
        await currentUser.RequireAsync(Permission.ReceiptCreate);
        await using var db = await dbFactory.CreateDbContextAsync();
        var s = await db.NumberSeries.SingleAsync(x => x.Code == "RECEIPT");
        return s.Prefix + s.NextNo;
    }

    // Saves a receipt (P3): pays the ticked invoices in full, keeps any extra as an advance, in one transaction.
    public async Task<Result<long>> CreateAsync(ReceiptForm form)
    {
        var me = await currentUser.RequireAsync(Permission.ReceiptCreate);
        if (FormValidator.FirstError(form) is { } error) return Result<long>.Fail(error);
        if (form.IsEmployee ? form.SalesPersonId <= 0 : form.PartyId <= 0)
            return Result<long>.Fail(form.IsEmployee ? "Choose the employee." : "Choose the party.");
        if (form.Mode != PaymentMode.Cash && !me.Has(Permission.ReceiptBankUpi))
            return Result<long>.Fail("Your role can record cash receipts only.");
        // Client decision (Nov 2026, final design): no Reference No. box, so it is optional for every mode
        // (was required for Bank and UPI, FR-TXN-03). A reference sent by older screens is still stored.

        var amount = Money.FromRupees(form.Amount);
        await using var db = await dbFactory.CreateDbContextAsync();
        await using var tx = await db.Database.BeginTransactionAsync();

        var partyName = form.IsEmployee
            ? await db.SalesPersons.Where(p => p.Id == form.SalesPersonId && p.Status == RecordStatus.Active).Select(p => p.Name).SingleOrDefaultAsync()
            : await PartyNameAsync(db, form.PartyType, form.PartyId);
        if (partyName is null) return Result<long>.Fail("Party not found.");

        // The receipt pays the invoices the user ticked, in full; money left over stays on the party's
        // account as an advance (Advances.cs), used by their next invoices.
        // Nothing ticked (FR-TXN-09): whole open invoices, oldest first; the rest is an advance.
        // Either way an invoice is never part paid (client decision, Nov 2026).
        List<(Invoice Invoice, string VehicleNo)> open = form.IsEmployee ? [] : await OpenInvoicesAsync(db, form.PartyType, form.PartyId);
        if (form.IsEmployee)
        {
            var employeeDue = await db.LedgerEntries.Where(e => e.AccountId == SystemAccounts.AdvanceSalary)
                .SumAsync(e => (long?)(e.DebitPaise - e.CreditPaise)) ?? 0;
            if (employeeDue <= 0 || amount > employeeDue)
                return Result<long>.Fail("The receipt cannot be more than this employee's outstanding salary advance.");
        }
        if (form.InvoiceIds.Count > 0)
        {
            var wanted = form.InvoiceIds.ToHashSet();
            var chosen = open.Where(o => wanted.Contains(o.Invoice.Id)).ToList();
            if (chosen.Count != wanted.Count)
                return Result<long>.Fail("One of the chosen invoices is no longer pending for this party. Choose the invoices again.");
            // Use money already held as an advance against these invoices first. The new receipt
            // only needs to cover the balance, so reports and the ledger remain tied to the
            // original receipt that brought the advance in.
            foreach (var (invoice, _) in chosen.OrderBy(o => o.Invoice.InvoiceNo))
                await Advances.ApplyToAsync(db, invoice, allowPartial: true);
            var total = chosen.Sum(o => o.Invoice.AmountPaise - o.Invoice.AllocatedPaise);
            if (amount < total)
                return Result<long>.Fail($"After redeeming available advance, the amount must cover the remaining selected invoices (₹{Money.Format(total)}). Untick an invoice or receive the full amount.");
            open = chosen;
        }
        var allocations = Allocate(open, amount);

        long? supplier = !form.IsEmployee && form.PartyType == PartyType.Supplier ? form.PartyId : null;
        long? customer = !form.IsEmployee && form.PartyType == PartyType.Customer ? form.PartyId : null;
        var partyAccount = form.IsEmployee ? SystemAccounts.AdvanceSalary : SystemAccounts.ForParty(form.PartyType);
        var text = $"Receipt - {form.Mode}" + (string.IsNullOrWhiteSpace(form.ReferenceNo) ? "" : $" ref {form.ReferenceNo.Trim()}");

        // P3: Dr Cash/Bank/UPI, Cr party. The credit is split by vehicle so vehicle balances
        // move too (FR-TXN-10); the unallocated rest carries no vehicle tag (FR-LED-08).
        var lines = new List<LineDraft> { LineDraft.Dr(SystemAccounts.ForMode(form.Mode), amount, $"{text} - {partyName}") };
        foreach (var byVehicle in allocations.GroupBy(a => (a.VehicleId, a.VehicleNo)))
        {
            var invoices = string.Join(", ", byVehicle.Select(a => a.InvoiceNo));
            lines.Add(LineDraft.Cr(partyAccount, byVehicle.Sum(a => a.AllocatedPaise), $"{text} against {invoices}",
                supplier, customer, byVehicle.Key.VehicleId));
        }
        var unallocated = amount - allocations.Sum(a => a.AllocatedPaise);
        if (form.IsEmployee)
            lines.Add(LineDraft.Cr(partyAccount, amount, $"Salary advance repayment - {partyName}"));
        else if (unallocated > 0) lines.Add(LineDraft.Cr(partyAccount, unallocated, $"{text} (on account)", supplier, customer));

        var voucher = new Voucher
        {
            Type = VoucherType.Receipt,
            PartyType = form.IsEmployee ? null : form.PartyType,
            SalesPersonId = form.IsEmployee ? form.SalesPersonId : null,
            SupplierId = supplier,
            CustomerId = customer,
            Mode = form.Mode,
            ReferenceNo = PartyRules.TidyOrNull(form.ReferenceNo),
            AmountPaise = amount,
            Narration = PartyRules.TidyOrNull(form.Narration),
        };
        try
        {
            await poster.PostAsync(db, voucher, lines, me);
        }
        catch (BusinessRuleException ex)
        {
            return Result<long>.Fail(ex.Message);
        }

        var invoiceIds = allocations.Select(a => a.InvoiceId).ToList();
        var invoicesById = await db.Invoices.Where(i => invoiceIds.Contains(i.Id)).ToDictionaryAsync(i => i.Id);
        foreach (var a in allocations)
        {
            db.ReceiptAllocations.Add(new ReceiptAllocation { VoucherId = voucher.Id, InvoiceId = a.InvoiceId, VehicleId = a.VehicleId, AmountPaise = a.AllocatedPaise });
            var inv = invoicesById[a.InvoiceId];
            inv.AllocatedPaise += a.AllocatedPaise;
            inv.Status = inv.AllocatedPaise >= inv.AmountPaise ? InvoiceStatus.Paid : InvoiceStatus.PartPaid;
        }

        ActivityLogger.Add(db, Now, me, ActivityCategory.Finance, "RECEIPT_CREATED", nameof(Voucher), voucher.Id,
            after: new { voucher.DisplayNo, Party = partyName, Mode = form.Mode.ToString(), voucher.AmountPaise, UnallocatedPaise = form.IsEmployee ? 0 : unallocated });
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return Result<long>.Success(voucher.Id);
    }

    // FR-TXN-11: a receipt is never edited; it is cancelled (reversal) and entered again.
    public async Task<Result> CancelAsync(long voucherId, string reason, int version)
    {
        var me = await currentUser.RequireAsync(Permission.ReceiptCancel);
        if (string.IsNullOrWhiteSpace(reason)) return Result.Fail("A reason is required to cancel a receipt.");

        await using var db = await dbFactory.CreateDbContextAsync();
        await using var tx = await db.Database.BeginTransactionAsync();
        var voucher = await db.Vouchers.SingleOrDefaultAsync(v => v.Id == voucherId && v.Type == VoucherType.Receipt);
        if (voucher is null) return Result.Fail("Receipt not found.");
        if (voucher.Version != version) return Result.Fail(Messages.ChangedBySomeoneElse);

        try
        {
            var reversal = await poster.ReverseAsync(db, voucherId, reason, me);

            // Give the money back to the invoices it had paid.
            var allocations = await db.ReceiptAllocations.Where(a => a.VoucherId == voucherId && a.IsActive).ToListAsync();
            var ids = allocations.Select(a => a.InvoiceId).ToList();
            var invoices = await db.Invoices.Where(i => ids.Contains(i.Id)).ToDictionaryAsync(i => i.Id);
            foreach (var a in allocations)
            {
                a.IsActive = false;
                var inv = invoices[a.InvoiceId];
                inv.AllocatedPaise -= a.AmountPaise;
                if (inv.Status != InvoiceStatus.Cancelled)
                    inv.Status = inv.AllocatedPaise == 0 ? InvoiceStatus.Posted : InvoiceStatus.PartPaid;
            }

            ActivityLogger.Add(db, Now, me, ActivityCategory.Finance, "RECEIPT_CANCELLED", nameof(Voucher), voucherId,
                new { Status = "Posted" }, new { Status = "Cancelled", Reversal = reversal.DisplayNo }, reason.Trim());
            await db.SaveChangesAsync();
        }
        catch (BusinessRuleException ex)
        {
            return Result.Fail(ex.Message);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Result.Fail(Messages.ChangedBySomeoneElse);
        }
        await tx.CommitAsync();
        return Result.Success();
    }

    // FR-TXN-12: Receipt History with filters.
    public async Task<IReadOnlyList<ReceiptRow>> HistoryAsync(ReceiptFilter f)
    {
        await currentUser.RequireAsync(Permission.ReceiptCreate);
        await using var db = await dbFactory.CreateDbContextAsync();
        if (f.To < f.From) return [];
        var vouchers = await db.Vouchers.AsNoTracking()
            .Where(v => v.Type == VoucherType.Receipt
                && v.VoucherDate >= f.From && v.VoucherDate <= f.To
                && (f.PartyType == null || v.PartyType == f.PartyType)
                && (f.PartyId == null || v.SupplierId == f.PartyId || v.CustomerId == f.PartyId || v.SalesPersonId == f.PartyId)
                && (f.Mode == null || v.Mode == f.Mode)
                && (f.Status == null || v.Status == f.Status))
            .OrderByDescending(v => v.Number)
            .ThenByDescending(v => v.Id)
            .Select(v => new
            {
                v.Id,
                v.DisplayNo,
                v.VoucherDate,
                v.PartyType,
                v.SupplierId,
                v.CustomerId,
                v.SalesPersonId,
                v.Mode,
                v.ReferenceNo,
                v.AmountPaise,
                v.Status,
                v.CancelReason,
                v.Version,
            })
            .ToListAsync();
        if (vouchers.Count == 0) return [];
        var supplierNames = await db.Suppliers.IgnoreQueryFilters().AsNoTracking()
            .Select(s => new { s.Id, s.Name })
            .ToDictionaryAsync(s => s.Id, s => s.Name);
        var customerNames = await db.Customers.IgnoreQueryFilters().AsNoTracking()
            .Select(c => new { c.Id, c.Name })
            .ToDictionaryAsync(c => c.Id, c => c.Name);
        // Cancelled receipts keep showing what they had paid (their allocations are inactive).
        var voucherIds = vouchers.Select(v => v.Id).ToHashSet();
        var invoiceNos = await db.Invoices.AsNoTracking()
            .Select(i => new { i.Id, i.InvoiceNo, i.DisplayNo })
            .ToDictionaryAsync(i => i.Id);
        var allocations = await db.ReceiptAllocations.AsNoTracking()
            .Select(a => new { a.VoucherId, a.InvoiceId, a.IsActive, a.AmountPaise })
            .ToListAsync();
        var paid = allocations
            .Where(a => voucherIds.Contains(a.VoucherId) && invoiceNos.ContainsKey(a.InvoiceId))
            .Select(a => new
            {
                a.VoucherId,
                a.IsActive,
                a.AmountPaise,
                invoiceNos[a.InvoiceId].InvoiceNo,
                invoiceNos[a.InvoiceId].DisplayNo,
            })
            .ToList();
        var allocated = paid.Where(p => p.IsActive).GroupBy(p => p.VoucherId).ToDictionary(g => g.Key, g => g.Sum(p => p.AmountPaise));
        var numbers = paid.GroupBy(p => p.VoucherId)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<string>)g.OrderByDescending(p => p.InvoiceNo).Select(p => p.DisplayNo).Distinct().ToList());
        return vouchers.Select(v =>
        {
            var isEmployee = v.SalesPersonId is not null || (v.SupplierId is null && v.CustomerId is null && v.PartyType is null);
            return new ReceiptRow(v.Id, v.DisplayNo ?? "", v.VoucherDate, v.PartyType,
                isEmployee ? "Employee"
                : v.SupplierId is { } sid ? supplierNames.GetValueOrDefault(sid, "Supplier")
                : v.CustomerId is { } cid ? customerNames.GetValueOrDefault(cid, "Customer") : "—",
                v.Mode ?? PaymentMode.Cash, v.ReferenceNo, v.AmountPaise, allocated.GetValueOrDefault(v.Id), v.Status, v.CancelReason, v.Version)
            { InvoicesPaid = numbers.GetValueOrDefault(v.Id, []), IsEmployee = isEmployee };
        }).ToList();
    }

    // "Advance available" on the Receipt screen: money already received and not yet used by invoices.
    public async Task<long> AdvanceAvailableAsync(PartyType type, long partyId)
    {
        await currentUser.RequireAsync(Permission.ReceiptCreate);
        await using var db = await dbFactory.CreateDbContextAsync();
        return await Advances.AvailableAsync(db, type, partyId);
    }

    // The supplier's (or customer's) unpaid invoices for the "Pending invoices" list, newest first.
    public async Task<IReadOnlyList<PendingInvoice>> PendingInvoicesAsync(PartyType type, long partyId)
    {
        await currentUser.RequireAsync(Permission.ReceiptCreate);
        await using var db = await dbFactory.CreateDbContextAsync();
        var query = from i in db.Invoices
                    join v in db.Vehicles.IgnoreQueryFilters() on i.VehicleId equals v.Id
                    where (i.Status == InvoiceStatus.Posted || i.Status == InvoiceStatus.PartPaid) && i.BillToType == type
                        && (type == PartyType.Supplier ? i.SupplierId == partyId : i.CustomerId == partyId)
                        && i.AmountPaise > i.AllocatedPaise
                    orderby i.InvoiceNo descending
                    select new PendingInvoice(i.Id, i.DisplayNo, i.InvoiceDate, v.Code, v.VehicleNo, i.AmountPaise - i.AllocatedPaise);
        return await query.ToListAsync();
    }

    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    private static async Task<List<(Invoice Invoice, string VehicleNo)>> OpenInvoicesAsync(AppDbContext db, PartyType type, long partyId)
    {
        var query = from i in db.Invoices
                    join v in db.Vehicles on i.VehicleId equals v.Id
                    where (i.Status == InvoiceStatus.Posted || i.Status == InvoiceStatus.PartPaid) && i.BillToType == type
                        && (type == PartyType.Supplier ? i.SupplierId == partyId : i.CustomerId == partyId)
                    orderby i.InvoiceNo
                    select new { i, v.VehicleNo };
        return (await query.ToListAsync()).Select(x => (x.i, x.VehicleNo)).ToList();
    }

    // Oldest first, whole invoices only (no part payments): pays each invoice's full outstanding amount
    // while the money lasts and stops at the first invoice it cannot pay in full. The rest is an advance.
    private static List<AllocationLine> Allocate(List<(Invoice Invoice, string VehicleNo)> open, long amountPaise)
    {
        var result = new List<AllocationLine>();
        var left = amountPaise;
        foreach (var (inv, vehicleNo) in open)
        {
            var outstanding = inv.AmountPaise - inv.AllocatedPaise;
            if (outstanding <= 0) continue;
            if (outstanding > left) break;
            result.Add(new AllocationLine(inv.Id, inv.DisplayNo, inv.InvoiceDate, inv.VehicleId, vehicleNo, outstanding, outstanding));
            left -= outstanding;
        }
        return result;
    }

    private static async Task<string?> PartyNameAsync(AppDbContext db, PartyType type, long id) =>
        type == PartyType.Supplier
            ? await db.Suppliers.Where(s => s.Id == id).Select(s => s.Name).SingleOrDefaultAsync()
            : await db.Customers.Where(c => c.Id == id).Select(c => c.Name).SingleOrDefaultAsync();
}
