using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using WaterBilling.Data;
using WaterBilling.Data.Entities;
using WaterBilling.Services.Common;
using WaterBilling.Services.Ledger;
using WaterBilling.Services.Masters;
using WaterBilling.Services.Security;

namespace WaterBilling.Services.Billing;

// Invoice rules in one place:
//   - Sales Invoice: one trip = Trips (1) x Rate, Cash (paid at once) or Credit (paid later by a receipt).
//   - Every save posts to the ledger in the SAME database transaction (invoice + ledger lines, or nothing).
//   - Editing reverses the old posting and posts the corrected one: ledger rows are never changed.
//   - Meter readings follow the chain rules in MeterReadingService.cs.

// Sales Invoice form (FR-INV-02 to 08).
public sealed class InvoiceForm
{
    [Range(1, long.MaxValue, ErrorMessage = "Choose a vehicle.")]
    public long VehicleId { get; set; }

    // "Created by": on the Sales login, the sales person making this invoice (several share one login).
    // Left empty on the Admin login: the Admin's invoices are always recorded as made by Admin.
    public long? SalesPersonId { get; set; }

    // Bill To: always the vehicle's supplier on the screen (customer billing is kept for older data).
    public PartyType BillToType { get; set; } = PartyType.Supplier;
    public long? CustomerId { get; set; }

    // Cash = paid at the counter (invoice Paid at once); Credit = paid later by a receipt.
    public InvoicePaymentMode PaymentMode { get; set; } = InvoicePaymentMode.Credit;

    [Range(1, 99, ErrorMessage = "Trip must be between 1 and 99.")]
    public int Trips { get; set; } = 1;

    [Rupees(AllowZero = false)] public decimal Rate { get; set; }

    [StringLength(200)] public string? RateReason { get; set; }
    [StringLength(300)] public string? Narration { get; set; }

    // Trip Timing: the date is picked, the time is typed ("11:05 AM"). Both In and Out are required.
    public DateOnly? InDate { get; set; }
    public string? InTime { get; set; }
    public DateOnly? OutDate { get; set; }
    public string? OutTime { get; set; }

    // Meter Readings in kL with one decimal, for each of the three meters. The Start is the previous trip's
    // End (typed only on a meter's first trip); an empty End, or an End equal to the Start, = meter not used.
    public decimal? Meter1Start { get; set; }
    public decimal? Meter1End { get; set; }
    public decimal? Meter2Start { get; set; }
    public decimal? Meter2End { get; set; }
    public decimal? Meter3Start { get; set; }
    public decimal? Meter3End { get; set; }

    // Meter replaced or reset (Admin only): the typed Start readings are used instead of the previous End.
    public bool MeterReplaced { get; set; }
    [StringLength(200)] public string? MeterReplacedReason { get; set; }
}

// The invoice edit screen: Capacity, Rate, In Time, Out Time and the meter End readings can change.
// Who is editing: a name from Sales Persons (Sales login; the Admin login is recorded as Admin).
public sealed class InvoiceRevision
{
    public long? EditedBySalesPersonId { get; set; }
    [Range(1, 1_000_000, ErrorMessage = "Capacity must be at least 1 litre.")] public int CapacityLitres { get; set; }
    [Rupees(AllowZero = false)] public decimal Rate { get; set; }
    public DateOnly? InDate { get; set; }
    public string? InTime { get; set; }
    public DateOnly? OutDate { get; set; }
    public string? OutTime { get; set; }
    public int Version { get; set; }

    // New meter readings (End readings; see MeterReadingService). Null: meters not changed.
    public MeterEdit? Meters { get; set; }
}

// What an edit did: the edited invoice (always the same one, same number) and the other invoices
// whose meter readings followed.
public sealed record EditOutcome(long InvoiceId, IReadOnlyList<MeterChange> MeterChanges);

// The Start reading a new invoice gets for one meter, and the invoice it comes from.
public sealed record MeterStart(int Meter, long? EndTenths, string? FromInvoiceNo)
{
    public decimal? Kl => EndTenths is { } t ? t / 10m : null;
}

// Everything the view screen and the PDF need about one invoice.
public sealed record InvoiceDetail(
    long Id, string DisplayNo, long InvoiceNo, DateOnly InvoiceDate, InvoiceStatus Status,
    string VehicleCode, string VehicleNo, string VehicleName, string SupplierName,
    PartyType BillToType, string BillToName, string? BillToAddress, string? BillToPhone,
    InvoicePaymentMode PaymentMode, string Material, string Quantity, string Measurement,
    int Trips, long VolumeTenths, long RatePaise, RateSource RateSource, long AmountPaise, long AllocatedPaise,
    string? Narration, string CreatedBy, DateTime CreatedAtUtc,   // CreatedBy: the chosen sales person
    string? CancelReason, DateTime? CancelledAtUtc, string? ReversalNo, int Version)
{
    // Final design: capacity at billing, trip times (UTC), meter readings, and the edit chain.
    public int CapacityLitres { get; init; }
    public DateTime? InTimeUtc { get; init; }
    public DateTime? OutTimeUtc { get; init; }
    public MeterReadings Meters { get; init; } = new(null, null, null, null, null, null);
    // Older data only: before 30/11/2026 an edit made a corrected copy with a new number.
    public string? ReplacesNo { get; init; }      // this invoice is the corrected copy of that one
    public string? ReplacedByNo { get; init; }    // this invoice was replaced by that corrected copy
}

public sealed record InvoiceRow(long Id, string DisplayNo, DateOnly InvoiceDate, string VehicleCode, string VehicleNo,
    string BillToName, InvoicePaymentMode PaymentMode, long AmountPaise, long AllocatedPaise, InvoiceStatus Status);

public class InvoiceService(IDbContextFactory<AppDbContext> dbFactory, ICurrentUser currentUser, TimeProvider clock,
    LedgerPoster poster, BusinessCalendar calendar)
{
    // The number the next invoice will get, shown before saving (FR-INV-01).
    public async Task<string> PeekNextNumberAsync()
    {
        await currentUser.RequireAsync(Permission.InvoiceView);
        await using var db = await dbFactory.CreateDbContextAsync();
        var series = await db.NumberSeries.SingleAsync(s => s.Code == "INVOICE");
        return series.Prefix + series.NextNo;
    }

    // Today's business date (6 PM to 6 PM day).
    public DateOnly BusinessDate() => calendar.Today();

    // What "Created by" shows for an invoice made on the Admin login.
    public const string AdminName = "Admin";

    // Saves a new invoice and posts it (P1, or P2 for Cash) in one transaction. Returns its id.
    public async Task<Result<long>> CreateAsync(InvoiceForm form)
    {
        var me = await currentUser.RequireAsync(Permission.InvoiceCreate);
        if (FormValidator.FirstError(form) is { } error) return Result<long>.Fail(error);

        await using var db = await dbFactory.CreateDbContextAsync();
        await using var tx = await db.Database.BeginTransactionAsync();

        // FR-VM-09: only an active vehicle of an active supplier can be invoiced.
        var vehicle = await VehicleService.Billable(db).Include(v => v.Supplier).SingleOrDefaultAsync(v => v.Id == form.VehicleId);
        if (vehicle is null) return Result<long>.Fail("This vehicle cannot be invoiced: it or its supplier is not active.");

        // Created by: Admin login = "Admin"; Sales login = a name from the Admin's Sales Persons list.
        SalesPerson? salesPerson = null;
        if (me.Role != UserRole.Admin)
        {
            salesPerson = await db.SalesPersons
                .SingleOrDefaultAsync(p => p.Id == form.SalesPersonId && p.Status == RecordStatus.Active);
            if (salesPerson is null) return Result<long>.Fail("Choose who is creating this invoice (Created by).");
        }
        var createdBy = salesPerson?.Name ?? AdminName;

        // Rate defaults from the vehicle. Changing it needs permission and a reason, and is logged (FR-INV-04).
        long ratePaise;
        try { ratePaise = Money.FromRupees(form.Rate); }
        catch (ArgumentException) { return Result<long>.Fail("Rate can have 2 decimal places at most."); }
        var overridden = ratePaise != vehicle.RatePaise;
        if (overridden)
        {
            if (!me.Has(Permission.InvoiceOverrideRate)) return Result<long>.Fail("You do not have permission to change the rate.");
            if (string.IsNullOrWhiteSpace(form.RateReason)) return Result<long>.Fail("Give a reason for changing the rate.");
        }

        var times = TripDetails.RequiredTimes(form.InDate, form.InTime, form.OutDate, form.OutTime);
        if (!times.Ok) return Result<long>.Fail(times.Error!);
        var meters = await ChainedMetersAsync(db, form, me);
        if (!meters.Ok) return Result<long>.Fail(meters.Error!);

        // Client change, Nov 2026: every invoice is Trip x Rate (no volume billing).
        var amount = InvoiceMath.Amount(form.Trips, ratePaise);
        if (amount <= 0) return Result<long>.Fail("The invoice amount must be above zero.");

        // Bill To: the vehicle's supplier, or a chosen active customer (FR-INV-08).
        long? customerId = null;
        string billToName = vehicle.Supplier!.Name;
        if (form.BillToType == PartyType.Customer)
        {
            var customer = await db.Customers.SingleOrDefaultAsync(c => c.Id == form.CustomerId && c.Status == RecordStatus.Active);
            if (customer is null) return Result<long>.Fail("Choose an active customer to bill.");
            customerId = customer.Id;
            billToName = customer.Name;
        }
        Voucher voucher;
        try
        {
            voucher = await PostSaleAsync(db, vehicle, form.BillToType, customerId, form.PaymentMode, form.Trips, amount,
                PartyRules.TidyOrNull(form.Narration), me);
        }
        catch (BusinessRuleException ex)
        {
            return Result<long>.Fail(ex.Message);
        }

        var invoice = new Invoice
        {
            InvoiceNo = voucher.Number,
            DisplayNo = voucher.DisplayNo,
            InvoiceDate = voucher.VoucherDate,
            VehicleId = vehicle.Id,
            SupplierId = vehicle.SupplierId,
            BillToType = form.BillToType,
            CustomerId = customerId,
            PaymentMode = form.PaymentMode,
            Trips = form.Trips,
            VolumeTenths = meters.Value!.VolumeTenths,   // information only: billing is per trip
            CapacityLitres = vehicle.TankCapacityLitres,
            InTimeUtc = times.Value!.InUtc,
            OutTimeUtc = times.Value.OutUtc,
            Meter1StartTenths = meters.Value.Start1, Meter1EndTenths = meters.Value.End1,
            Meter2StartTenths = meters.Value.Start2, Meter2EndTenths = meters.Value.End2,
            Meter3StartTenths = meters.Value.Start3, Meter3EndTenths = meters.Value.End3,
            BillingBasis = BillingBasis.Trip,
            RatePaise = ratePaise,
            RateSource = overridden ? RateSource.Overridden : RateSource.Master,
            AmountPaise = amount,
            AllocatedPaise = form.PaymentMode == InvoicePaymentMode.Cash ? amount : 0,
            Status = form.PaymentMode == InvoicePaymentMode.Cash ? InvoiceStatus.Paid : InvoiceStatus.Posted,
            Narration = voucher.Narration,
            VoucherId = voucher.Id,
            SalesPersonId = salesPerson?.Id,
            CreatedByUserId = me.Id,
            CreatedAtUtc = Now,
            Version = 1,
        };
        db.Invoices.Add(invoice);
        await db.SaveChangesAsync();

        // The party's advance (money received earlier and kept on account) pays this invoice at once.
        var fromAdvance = await WaterBilling.Services.Accounts.Advances.ApplyToAsync(db, invoice);

        if (form.MeterReplaced)
            ActivityLogger.Add(db, Now, me, ActivityCategory.Billing, "INVOICE_METER_REPLACED", nameof(Invoice), invoice.Id,
                after: new { invoice.DisplayNo, Meter1Start = invoice.Meter1StartTenths, Meter2Start = invoice.Meter2StartTenths, Meter3Start = invoice.Meter3StartTenths },
                reason: form.MeterReplacedReason!.Trim(), doneBy: createdBy);
        ActivityLogger.Add(db, Now, me, ActivityCategory.Billing, "INVOICE_CREATED", nameof(Invoice), invoice.Id,
            after: new { invoice.DisplayNo, CreatedBy = createdBy, vehicle.VehicleNo, BillTo = billToName, Mode = form.PaymentMode.ToString(), invoice.AmountPaise,
                PaidFromAdvancePaise = fromAdvance }, doneBy: createdBy);
        if (overridden)
        {
            ActivityLogger.Add(db, Now, me, ActivityCategory.Billing, "INVOICE_RATE_OVERRIDDEN", nameof(Invoice), invoice.Id,
                new { RatePaise = vehicle.RatePaise }, new { RatePaise = ratePaise }, form.RateReason!.Trim());
        }
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return Result<long>.Success(invoice.Id);
    }

    // FR-INV-12: cancel = reason + reversal. The number is kept and the invoice shows Cancelled.
    public async Task<Result> CancelAsync(long id, string reason, int version)
    {
        var me = await currentUser.RequireAsync(Permission.InvoiceCancel);
        if (string.IsNullOrWhiteSpace(reason)) return Result.Fail("A reason is required to cancel an invoice.");

        await using var db = await dbFactory.CreateDbContextAsync();
        await using var tx = await db.Database.BeginTransactionAsync();
        var invoice = await db.Invoices.SingleOrDefaultAsync(i => i.Id == id);
        if (invoice is null) return Result.Fail("Invoice not found.");
        if (invoice.Version != version) return Result.Fail(Messages.ChangedBySomeoneElse);
        if (invoice.Status == InvoiceStatus.Cancelled) return Result.Fail($"{invoice.DisplayNo} is already cancelled.");
        // Money matched from an advance goes back to the advance; a receipt that was ticked for this
        // invoice must be cancelled first (as before).
        var advanceParts = await db.ReceiptAllocations.Where(a => a.InvoiceId == invoice.Id && a.IsActive).ToListAsync();
        if (invoice.PaymentMode == InvoicePaymentMode.Credit && advanceParts.Any(a => !a.FromAdvance))
        {
            var receipts = await ReceiptsAllocatedToAsync(db, invoice.Id);
            return Result.Fail($"Receipts are allocated to this invoice ({receipts}). Cancel those receipts first.");
        }
        foreach (var a in advanceParts) a.IsActive = false;
        invoice.AllocatedPaise -= advanceParts.Sum(a => a.AmountPaise);

        try
        {
            var reversal = await poster.ReverseAsync(db, invoice.VoucherId, reason, me);
            invoice.Status = InvoiceStatus.Cancelled;
            invoice.ReversalVoucherId = reversal.Id;
            invoice.CancelReason = reason.Trim();
            invoice.CancelledByUserId = me.Id;
            invoice.CancelledAtUtc = Now;
            ActivityLogger.Add(db, Now, me, ActivityCategory.Billing, "INVOICE_CANCELLED", nameof(Invoice), invoice.Id,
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

    // Same as EditAsync, for callers that only need the invoice id.
    public async Task<Result<long>> ReviseAsync(long id, InvoiceRevision r)
    {
        var outcome = await EditAsync(id, r);
        return outcome.Ok ? Result<long>.Success(outcome.Value!.InvoiceId) : Result<long>.Fail(outcome.Error!);
    }

    // Invoice Display > Edit (FR-INV-11): capacity, rate, In/Out time and meter End readings, saved on the
    // SAME invoice and number (client request, 30/11/2026). The ledger is never changed in place: money
    // changes reverse the old posting and post the corrected one. Everything is one transaction.
    public async Task<Result<EditOutcome>> EditAsync(long id, InvoiceRevision r)
    {
        var me = await currentUser.RequireAsync(Permission.InvoiceCancel);
        if (FormValidator.FirstError(r) is { } error) return Result<EditOutcome>.Fail(error);
        var times = TripDetails.RequiredTimes(r.InDate, r.InTime, r.OutDate, r.OutTime);
        if (!times.Ok) return Result<EditOutcome>.Fail(times.Error!);

        await using var db = await dbFactory.CreateDbContextAsync();
        await using var tx = await db.Database.BeginTransactionAsync();
        var old = await db.Invoices.SingleOrDefaultAsync(i => i.Id == id);
        if (old is null) return Result<EditOutcome>.Fail("Invoice not found.");
        if (old.Version != r.Version) return Result<EditOutcome>.Fail(Messages.ChangedBySomeoneElse);
        if (old.Status == InvoiceStatus.Cancelled) return Result<EditOutcome>.Fail($"{old.DisplayNo} is cancelled and cannot be edited.");

        // Who is editing: Admin login = "Admin"; Sales login = an active name from Sales Persons.
        string editor = AdminName;
        if (me.Role != UserRole.Admin)
        {
            var person = await db.SalesPersons.SingleOrDefaultAsync(p => p.Id == r.EditedBySalesPersonId && p.Status == RecordStatus.Active);
            if (person is null) return Result<EditOutcome>.Fail("Choose which salesperson is editing.");
            editor = person.Name;
        }

        var ratePaise = Money.FromRupees(r.Rate);
        var inUtc = times.Value!.InUtc;
        var outUtc = times.Value.OutUtc;
        static DateTime? Utc(DateTime? t) => t is { } v ? DateTime.SpecifyKind(v, DateTimeKind.Utc) : null;
        if (ratePaise == old.RatePaise && r.CapacityLitres == old.CapacityLitres && inUtc == Utc(old.InTimeUtc) && outUtc == Utc(old.OutTimeUtc))
        {
            // Only meter readings (no money): corrected on the same invoice, keeping its number.
            if (r.Meters is null) return Result<EditOutcome>.Fail("Nothing was changed.");
            var onlyMeters = await MeterReadingService.ApplyAsync(db, old, r.Meters, me, editor, Now);
            if (!onlyMeters.Ok) return Result<EditOutcome>.Fail(onlyMeters.Error!);
            if (!onlyMeters.Value!.Changed) return Result<EditOutcome>.Fail("Nothing was changed.");
            old.Version++;
            await db.SaveChangesAsync();
            await tx.CommitAsync();
            return Result<EditOutcome>.Success(new(old.Id, onlyMeters.Value.Others));
        }

        var amount = InvoiceMath.Amount(old.Trips, ratePaise);
        if (old.PaymentMode == InvoicePaymentMode.Credit && old.AllocatedPaise > amount)
            return Result<EditOutcome>.Fail($"₹{Money.Format(old.AllocatedPaise)} has already been received against {old.DisplayNo}; the new amount cannot be lower than that.");

        // Client request (Nov 2026): the edit is saved on the SAME invoice (same number). The ledger stays
        // permanent: the old posting is reversed and the corrected one is posted as a journal entry
        // (JV-n, so no invoice number is used up), both quoting the invoice's own date.
        var vehicle = await db.Vehicles.IgnoreQueryFilters().SingleAsync(v => v.Id == old.VehicleId);
        var reason = $"Invoice {old.DisplayNo} edited by {editor}";
        var before = new { old.DisplayNo, old.CapacityLitres, old.RatePaise, old.AmountPaise, InTime = Show(Utc(old.InTimeUtc)), OutTime = Show(Utc(old.OutTimeUtc)) };
        Voucher corrected;
        try
        {
            await poster.ReverseAsync(db, old.VoucherId, reason, me);
            corrected = await PostSaleAsync(db, vehicle, old.BillToType, old.CustomerId, old.PaymentMode, old.Trips, amount,
                $"Invoice {old.DisplayNo} corrected (edited by {editor})", me, VoucherType.Journal, old.InvoiceDate);
        }
        catch (BusinessRuleException ex)
        {
            return Result<EditOutcome>.Fail(ex.Message);
        }

        old.RatePaise = ratePaise;
        old.RateSource = ratePaise == vehicle.RatePaise ? RateSource.Master : RateSource.Overridden;
        old.AmountPaise = amount;
        old.CapacityLitres = r.CapacityLitres;
        old.InTimeUtc = inUtc;
        old.OutTimeUtc = outUtc;
        old.VoucherId = corrected.Id;
        if (old.PaymentMode == InvoicePaymentMode.Cash) old.AllocatedPaise = amount;
        old.Status = old.PaymentMode == InvoicePaymentMode.Cash || old.AllocatedPaise >= amount ? InvoiceStatus.Paid
            : old.AllocatedPaise > 0 ? InvoiceStatus.PartPaid : InvoiceStatus.Posted;
        // A higher amount is paid from the party's advance when the advance covers all of it.
        await WaterBilling.Services.Accounts.Advances.ApplyToAsync(db, old);
        old.Version++;

        ActivityLogger.Add(db, Now, me, ActivityCategory.Billing, "INVOICE_EDITED", nameof(Invoice), old.Id, before,
            new { old.DisplayNo, old.CapacityLitres, old.RatePaise, old.AmountPaise, InTime = Show(inUtc), OutTime = Show(outUtc), Posting = corrected.DisplayNo, EditedBy = editor },
            reason, doneBy: editor);

        // New meter readings, on the same invoice.
        IReadOnlyList<MeterChange> meterChanges = [];
        if (r.Meters is not null)
        {
            var applied = await MeterReadingService.ApplyAsync(db, old, r.Meters, me, editor, Now);
            if (!applied.Ok) return Result<EditOutcome>.Fail(applied.Error!);   // nothing is kept: the transaction is not committed
            meterChanges = applied.Value!.Others;
        }
        try
        {
            await db.SaveChangesAsync();
        }
        catch (DbUpdateConcurrencyException)
        {
            return Result<EditOutcome>.Fail(Messages.ChangedBySomeoneElse);
        }
        await tx.CommitAsync();
        return Result<EditOutcome>.Success(new(old.Id, meterChanges));
    }

    private static string? Show(DateTime? utc) => utc is { } t ? IndianTime.FormatDateTime(t) : null;

    // One invoice with everything the screens and the PDF show.
    public async Task<InvoiceDetail?> GetAsync(long id)
    {
        await currentUser.RequireAsync(Permission.InvoiceView);
        await using var db = await dbFactory.CreateDbContextAsync();
        var row = await (
            from i in db.Invoices
            join v in db.Vehicles on i.VehicleId equals v.Id
            join s in db.Suppliers on i.SupplierId equals s.Id
            join u in db.Users on i.CreatedByUserId equals u.Id
            join c in db.Customers on i.CustomerId equals c.Id into cj
            from c in cj.DefaultIfEmpty()
            join r in db.Vouchers on i.ReversalVoucherId equals r.Id into rj
            from r in rj.DefaultIfEmpty()
            join p in db.SalesPersons.IgnoreQueryFilters() on i.SalesPersonId equals p.Id into pj   // removed names still show
            from p in pj.DefaultIfEmpty()
            join o in db.Invoices on i.ReplacesInvoiceId equals o.Id into oj
            from o in oj.DefaultIfEmpty()
            join n in db.Invoices on i.ReplacedByInvoiceId equals n.Id into nj
            from n in nj.DefaultIfEmpty()
            where i.Id == id
            // No sales person: made on the Admin login ("Admin"), or made before the "Created by" list (login's name).
            select new { i, v, s, CreatedBy = p != null ? p.Name : u.Role == UserRole.Admin ? AdminName : u.FullName, Customer = c, ReversalNo = r == null ? null : r.DisplayNo,
                     ReplacesNo = o == null ? null : o.DisplayNo, ReplacedByNo = n == null ? null : n.DisplayNo }
        ).SingleOrDefaultAsync();
        if (row is null) return null;

        var inv = row.i;
        var toCustomer = inv.BillToType == PartyType.Customer;
        return new InvoiceDetail(
            inv.Id, inv.DisplayNo, inv.InvoiceNo, inv.InvoiceDate, inv.Status,
            row.v.Code, row.v.VehicleNo, row.v.Nickname, row.s.Name,
            inv.BillToType, toCustomer ? row.Customer!.Name : row.s.Name,
            toCustomer ? row.Customer!.Address : row.s.Address, toCustomer ? row.Customer!.Phone : row.s.Phone,
            inv.PaymentMode, inv.Material, InvoiceMath.Quantity(inv.BillingBasis, inv.Trips, inv.VolumeTenths), inv.Measurement,
            inv.Trips, inv.VolumeTenths, inv.RatePaise, inv.RateSource, inv.AmountPaise, inv.AllocatedPaise,
            inv.Narration, row.CreatedBy, inv.CreatedAtUtc, inv.CancelReason, inv.CancelledAtUtc, row.ReversalNo, inv.Version)
        {
            CapacityLitres = inv.CapacityLitres,
            InTimeUtc = inv.InTimeUtc is { } t1 ? DateTime.SpecifyKind(t1, DateTimeKind.Utc) : null,
            OutTimeUtc = inv.OutTimeUtc is { } t2 ? DateTime.SpecifyKind(t2, DateTimeKind.Utc) : null,
            Meters = new MeterReadings(inv.Meter1StartTenths, inv.Meter1EndTenths, inv.Meter2StartTenths, inv.Meter2EndTenths,
                                       inv.Meter3StartTenths, inv.Meter3EndTenths),
            ReplacesNo = row.ReplacesNo,
            ReplacedByNo = row.ReplacedByNo,
        };
    }

    // Search box on the Sales Invoice toolbar: "7231" (or "INV-7231" for old invoices) -> that invoice.
    public async Task<long?> FindByNumberAsync(string? text)
    {
        await currentUser.RequireAsync(Permission.InvoiceView);
        var digits = new string((text ?? "").Where(char.IsDigit).ToArray());
        if (digits.Length == 0 || !long.TryParse(digits, out var no)) return null;
        await using var db = await dbFactory.CreateDbContextAsync();
        return await db.Invoices.Where(i => i.InvoiceNo == no).Select(i => (long?)i.Id).FirstOrDefaultAsync();
    }

    // Meter readings carry on from invoice to invoice: a new invoice's Start reading for each meter is
    // the End reading of that meter on the last trip that used it (trip order as in MeterChain;
    // cancelled invoices do not count). Null when the meter was never used.
    public async Task<IReadOnlyList<MeterStart>> MeterStartsAsync()
    {
        await currentUser.RequireAsync(Permission.InvoiceCreate);
        await using var db = await dbFactory.CreateDbContextAsync();
        var last = await MeterChain.LastEndsAsync(db);
        return [.. Enumerable.Range(1, 3).Select(m => new MeterStart(m, last[m].End, last[m].InvoiceNo))];
    }

    // The readings a new invoice gets (meter rules in MeterReadingService.cs):
    //   - a meter with no End, or with its End equal to its Start, was not used on this trip
    //     (the screen pre-fills each End with the last End, so untouched meters are left out);
    //   - a used meter starts at its last End reading; the Start is typed only on the meter's first trip,
    //     or by the Admin for a replaced meter, with a reason.
    private static async Task<Result<MeterReadings>> ChainedMetersAsync(AppDbContext db, InvoiceForm form, UserInfo me)
    {
        if (form.MeterReplaced)
        {
            if (me.Role != UserRole.Admin) return Result<MeterReadings>.Fail("Only the Admin can set a new start reading for a replaced or reset meter.");
            if (string.IsNullOrWhiteSpace(form.MeterReplacedReason)) return Result<MeterReadings>.Fail("Give a reason for the new start reading (meter replaced or reset).");
        }
        var last = await MeterChain.LastEndsAsync(db);
        var values = new long?[7];
        decimal?[] typed = [null, form.Meter1Start, form.Meter1End, form.Meter2Start, form.Meter2End, form.Meter3Start, form.Meter3End];
        for (var m = 1; m <= 3; m++)
        {
            var end = MeterChain.Tenths(typed[m * 2], m);
            if (!end.Ok) return Result<MeterReadings>.Fail(end.Error!);
            if (end.Value is null) continue;                                  // meter not used on this trip
            var start = MeterChain.Tenths(typed[m * 2 - 1], m);
            if (!start.Ok) return Result<MeterReadings>.Fail(start.Error!);

            long s;
            if (form.MeterReplaced && start.Value is { } reset) s = reset;
            else if (last[m].End is { } previous)
            {
                if (start.Value is { } t && t != previous) return Result<MeterReadings>.Fail(MeterChain.LockedStart(m, last[m].InvoiceNo));
                s = previous;
            }
            else if (start.Value is { } first) s = first;
            else return Result<MeterReadings>.Fail($"Meter {m}: type the start reading. This is the meter's first trip.");

            if (end.Value < s) return Result<MeterReadings>.Fail($"Meter {m}: the end reading cannot be lower than the start reading ({Volume.Format(s)}).");
            if (end.Value == s) continue;                                     // End left at the Start (pre-filled): meter not used
            values[m * 2 - 1] = s;
            values[m * 2] = end.Value;
        }
        return Result<MeterReadings>.Success(new MeterReadings(values[1], values[2], values[3], values[4], values[5], values[6]));
    }

    // The newest invoice, where Previous starts from on a blank Sales Invoice.
    public async Task<long?> LatestAsync()
    {
        await currentUser.RequireAsync(Permission.InvoiceView);
        await using var db = await dbFactory.CreateDbContextAsync();
        return await db.Invoices.OrderByDescending(i => i.InvoiceNo).Select(i => (long?)i.Id).FirstOrDefaultAsync();
    }

    // FR-INV-14: Previous / Next by invoice number.
    public async Task<long?> NeighbourAsync(long invoiceNo, bool next)
    {
        await currentUser.RequireAsync(Permission.InvoiceView);
        await using var db = await dbFactory.CreateDbContextAsync();
        var query = next
            ? db.Invoices.Where(i => i.InvoiceNo > invoiceNo).OrderBy(i => i.InvoiceNo)
            : db.Invoices.Where(i => i.InvoiceNo < invoiceNo).OrderByDescending(i => i.InvoiceNo);
        return await query.Select(i => (long?)i.Id).FirstOrDefaultAsync();
    }

    // Invoices in a date range, newest first (Dashboard, older lists).
    public async Task<IReadOnlyList<InvoiceRow>> ListAsync(DateOnly fromDate, DateOnly toDate, long? supplierId = null, long? vehicleId = null, int? take = null)
    {
        await currentUser.RequireAsync(Permission.InvoiceView);
        await using var db = await dbFactory.CreateDbContextAsync();
        var query =
            from i in db.Invoices
            join v in db.Vehicles on i.VehicleId equals v.Id
            join s in db.Suppliers on i.SupplierId equals s.Id
            join c in db.Customers on i.CustomerId equals c.Id into cj
            from c in cj.DefaultIfEmpty()
            where i.InvoiceDate >= fromDate && i.InvoiceDate <= toDate
                && (supplierId == null || i.SupplierId == supplierId)
                && (vehicleId == null || i.VehicleId == vehicleId)
            orderby i.InvoiceNo descending
            select new InvoiceRow(i.Id, i.DisplayNo, i.InvoiceDate, v.Code, v.VehicleNo,
                c == null ? s.Name : c.Name, i.PaymentMode, i.AmountPaise, i.AllocatedPaise, i.Status);
        return take is { } n ? await query.Take(n).ToListAsync() : await query.ToListAsync();
    }

    private static async Task<string> ReceiptsAllocatedToAsync(AppDbContext db, long invoiceId)
    {
        var numbers = await (from a in db.ReceiptAllocations
                             join v in db.Vouchers on a.VoucherId equals v.Id
                             where a.InvoiceId == invoiceId && a.IsActive
                             select v.DisplayNo).Distinct().ToListAsync();
        return string.Join(", ", numbers);
    }

    // Posts one sale: P1 (Dr party tagged with the vehicle, Cr Water Sales), plus P2 for a cash sale
    // (the cash comes in at once, through the party, so the trip shows on the party statement and nets to zero).
    // Used by a new invoice (Sales voucher, takes the next invoice number) and by an edit (Journal voucher
    // dated like the invoice, so no invoice number is used up). Throws BusinessRuleException.
    private async Task<Voucher> PostSaleAsync(AppDbContext db, Vehicle vehicle, PartyType billToType, long? customerId,
        InvoicePaymentMode mode, int trips, long amount, string? narration, UserInfo me,
        VoucherType type = VoucherType.Sales, DateOnly? valueDate = null)
    {
        long? supplierTag = billToType == PartyType.Supplier ? vehicle.SupplierId : null;
        var partyAccount = SystemAccounts.ForParty(billToType);
        var text = $"Water sales - {vehicle.VehicleNo} ({trips} {(trips == 1 ? "trip" : "trips")})";
        var lines = new List<LineDraft>
        {
            LineDraft.Dr(partyAccount, amount, text, supplierTag, customerId, vehicle.Id),
            LineDraft.Cr(SystemAccounts.WaterSales, amount, text, vehicle: vehicle.Id),
        };
        if (mode == InvoicePaymentMode.Cash)
        {
            lines.Add(LineDraft.Dr(SystemAccounts.Cash, amount, $"Cash received - {vehicle.VehicleNo}"));
            lines.Add(LineDraft.Cr(partyAccount, amount, $"Cash received - {vehicle.VehicleNo}", supplierTag, customerId, vehicle.Id));
        }
        var voucher = new Voucher
        {
            Type = type,
            PartyType = billToType,
            SupplierId = supplierTag,
            CustomerId = customerId,
            VehicleId = vehicle.Id,
            Mode = mode == InvoicePaymentMode.Cash ? PaymentMode.Cash : null,
            AmountPaise = amount,
            Narration = narration,
        };
        return await poster.PostAsync(db, voucher, lines, me, valueDate: valueDate);
    }

    private DateTime Now => clock.GetUtcNow().UtcDateTime;
}
