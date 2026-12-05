using WaterBilling.Data.Entities;
using WaterBilling.Services.Accounts;
using WaterBilling.Services.Billing;
using WaterBilling.Services.Ledger;
using WaterBilling.Services.Security;
using WaterBilling.Tests.Billing;

namespace WaterBilling.Tests.Accounts;

public class ReceiptServiceTests : BillingFixture
{
    private ReceiptService Rcp => Svc.Receipts;

    private async Task<long> CreditInvoiceAsync(long vehicle) =>
        (await Svc.Invoices.CreateAsync(new InvoiceForm
        { InDate = new DateOnly(2026, 11, 5), InTime = "09:00 AM", OutDate = new DateOnly(2026, 11, 5), OutTime = "11:59 PM",
            SalesPersonId = Seller,
            VehicleId = vehicle, Rate = vehicle == TripVehicle ? 150 : 129.68m,
        })).Value;

    private ReceiptForm Form(decimal amount, PaymentMode mode = PaymentMode.Cash, string? reference = null) =>
        new() { PartyType = PartyType.Supplier, PartyId = Supplier, Amount = amount, Mode = mode, ReferenceNo = reference };

    [Fact]
    public async Task FR_TXN_06_P3_Receipt_Posts_Cash_And_Party()
    {
        var id = (await Rcp.CreateAsync(Form(500))).Value;

        using var ctx = Db.NewContext();
        var v = ctx.Vouchers.Single(x => x.Id == id);
        Assert.Equal("RV-1", v.DisplayNo);
        Assert.Equal(50000, await LedgerQueries.AccountBalanceAsync(ctx, SystemAccounts.Cash));
        Assert.Equal(-50000, await LedgerQueries.PartyBalanceAsync(ctx, PartyType.Supplier, Supplier));
    }

    [Theory]
    [InlineData(PaymentMode.Bank)]
    [InlineData(PaymentMode.Upi)]
    // Client decision (Nov 2026, final design): no Reference No. box; Bank and UPI receipts save without one.
    // A reference that is given is still stored.
    public async Task FR_TXN_03_Reference_Is_Optional_For_Bank_And_Upi(PaymentMode mode)
    {
        Assert.True((await Rcp.CreateAsync(Form(100, mode))).Ok);
        var withRef = (await Rcp.CreateAsync(Form(100, mode, "UTR123"))).Value;

        using var ctx = Db.NewContext();
        Assert.Equal(20000, await LedgerQueries.AccountBalanceAsync(ctx, SystemAccounts.ForMode(mode)));
        Assert.Equal("UTR123", ctx.Vouchers.Single(v => v.Id == withRef).ReferenceNo);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public async Task FR_TXN_05_Amount_Must_Be_Above_Zero(decimal amount) =>
        Assert.False((await Rcp.CreateAsync(Form(amount))).Ok);

    [Fact]
    public async Task FR_TXN_09_Pays_Whole_Invoices_Oldest_First_And_Keeps_The_Rest_As_Advance()
    {
        var inv1 = await CreditInvoiceAsync(TripVehicle);                 // 150.00
        var inv2 = await CreditInvoiceAsync(VolumeVehicle);               // 129.68
        var inv3 = await CreditInvoiceAsync(TripVehicle);                 // 150.00

        await Rcp.CreateAsync(Form(200));                                 // pays inv1; 50.00 cannot pay inv2 in full: advance
        using (var mid = Db.NewContext())
            Assert.Equal((0L, InvoiceStatus.Posted), (mid.Invoices.Single(i => i.Id == inv2).AllocatedPaise, mid.Invoices.Single(i => i.Id == inv2).Status));
        await Rcp.CreateAsync(Form(300));                                 // pays inv2 (129.68) and inv3 (150); 20.32 more advance

        using var ctx = Db.NewContext();
        var statuses = ctx.Invoices.OrderBy(i => i.InvoiceNo).Select(i => new { i.Status, i.AllocatedPaise }).ToList();
        Assert.All(statuses, s => Assert.Equal(InvoiceStatus.Paid, s.Status));
        Assert.Equal(-7032, await LedgerQueries.PartyBalanceAsync(ctx, PartyType.Supplier, Supplier));
        var (total, vehicles, unallocated) = await LedgerQueries.SupplierSplitAsync(ctx, Supplier);
        Assert.Equal(0, vehicles);                // each vehicle is fully paid
        Assert.Equal(-7032, unallocated);         // the advance sits on the supplier, not a vehicle
        Assert.Equal(total, vehicles + unallocated);   // FR-LED-08
    }

    [Fact]
    public async Task FR_TXN_10_Less_Than_The_Oldest_Invoice_Is_Kept_As_Advance_Not_Part_Paid()
    {
        await CreditInvoiceAsync(TripVehicle);
        await Rcp.CreateAsync(Form(100));

        using var ctx = Db.NewContext();
        Assert.Equal(InvoiceStatus.Posted, ctx.Invoices.Single().Status);    // still Not paid
        Assert.Equal(15000, await LedgerQueries.LastVehicleRunningBalanceAsync(ctx, SystemAccounts.SupplierReceivables, Supplier, null, TripVehicle));
        Assert.Equal(5000, await LedgerQueries.PartyBalanceAsync(ctx, PartyType.Supplier, Supplier));   // owes 150 - 100 advance
        Assert.Equal(10000, await Rcp.AdvanceAvailableAsync(PartyType.Supplier, Supplier));
    }

    [Fact]
    public async Task Cash_Invoices_Are_Not_Allocated_Again()
    {
        await Svc.Invoices.CreateAsync(new InvoiceForm { InDate = new DateOnly(2026, 11, 5), InTime = "09:00 AM", OutDate = new DateOnly(2026, 11, 5), OutTime = "11:59 PM", SalesPersonId = Seller, VehicleId = TripVehicle, Rate = 150, PaymentMode = InvoicePaymentMode.Cash });

        Assert.Empty(await Rcp.PendingInvoicesAsync(PartyType.Supplier, Supplier));
    }

    [Fact]
    public async Task Customer_Receipt_Pays_Customer_Invoices_Only()
    {
        await CreditInvoiceAsync(TripVehicle);   // supplier's invoice
        await Svc.Invoices.CreateAsync(new InvoiceForm { InDate = new DateOnly(2026, 11, 5), InTime = "09:00 AM", OutDate = new DateOnly(2026, 11, 5), OutTime = "11:59 PM", SalesPersonId = Seller, VehicleId = TripVehicle, Rate = 150, BillToType = PartyType.Customer, CustomerId = Customer });

        Assert.True((await Rcp.CreateAsync(new ReceiptForm { PartyType = PartyType.Customer, PartyId = Customer, Amount = 1000 })).Ok);

        using var ctx = Db.NewContext();
        Assert.Equal(InvoiceStatus.Paid, ctx.Invoices.Single(i => i.DisplayNo == "2").Status);     // the customer's invoice
        Assert.Equal(InvoiceStatus.Posted, ctx.Invoices.Single(i => i.DisplayNo == "1").Status);   // the supplier's is untouched
    }

    [Fact]
    public async Task Dispatch_Operator_Can_Take_Any_Mode()
    {
        Me.User = Db.AddUser(UserRole.SalesPerson);

        Assert.True((await Rcp.CreateAsync(Form(100))).Ok);
        Assert.True((await Rcp.CreateAsync(Form(100, PaymentMode.Upi, "UTR1"))).Ok);
    }

    [Fact]
    public async Task FR_TXN_11_Cancel_Reverses_And_Frees_The_Invoices()
    {
        var invoiceId = await CreditInvoiceAsync(TripVehicle);
        var receiptId = (await Rcp.CreateAsync(Form(150))).Value;

        // The invoice cannot be cancelled while the receipt pays it.
        var inv = (await Svc.Invoices.GetAsync(invoiceId))!;
        var blocked = await Svc.Invoices.CancelAsync(invoiceId, "wrong", inv.Version);
        Assert.False(blocked.Ok);
        Assert.Contains("RV-1", blocked.Error);

        Me.User = Db.AddUser(UserRole.SalesPerson);
        var row = Assert.Single(await Rcp.HistoryAsync(new ReceiptFilter(DateOnly.MinValue, DateOnly.MaxValue)));
        Assert.False((await Rcp.CancelAsync(receiptId, "", row.Version)).Ok);
        Assert.True((await Rcp.CancelAsync(receiptId, "Cheque bounced", row.Version)).Ok);

        using var ctx = Db.NewContext();
        Assert.Equal((InvoiceStatus.Posted, 0L), (ctx.Invoices.Single().Status, ctx.Invoices.Single().AllocatedPaise));
        Assert.Equal(15000, await LedgerQueries.PartyBalanceAsync(ctx, PartyType.Supplier, Supplier));
        Assert.Equal(0, await LedgerQueries.AccountBalanceAsync(ctx, SystemAccounts.Cash));
        Assert.All(ctx.ReceiptAllocations, a => Assert.False(a.IsActive));

        // Now the invoice can be cancelled.
        Me.User = Db.AddUser(UserRole.SalesPerson);
        inv = (await Svc.Invoices.GetAsync(invoiceId))!;
        Assert.True((await Svc.Invoices.CancelAsync(invoiceId, "wrong", inv.Version)).Ok);
    }

    [Fact]
    public async Task Billing_Clerk_Can_Cancel_Receipts()
    {
        var id = (await Rcp.CreateAsync(Form(100))).Value;
        var row = Assert.Single(await Rcp.HistoryAsync(new ReceiptFilter(DateOnly.MinValue, DateOnly.MaxValue)));
        Assert.True((await Rcp.CancelAsync(id, "x", row.Version)).Ok);
    }

    [Fact]
    public async Task FR_TXN_12_History_Filters_By_Mode_And_Status()
    {
        await Rcp.CreateAsync(Form(100));
        await Rcp.CreateAsync(Form(200, PaymentMode.Upi, "UTR9"));

        var all = new ReceiptFilter(DateOnly.MinValue, DateOnly.MaxValue);
        Assert.Equal(["RV-2", "RV-1"], (await Rcp.HistoryAsync(all)).Select(row => row.DisplayNo));
        Assert.Equal("RV-2", Assert.Single(await Rcp.HistoryAsync(all with { Mode = PaymentMode.Upi })).DisplayNo);
        Assert.Empty(await Rcp.HistoryAsync(all with { Status = VoucherStatus.Cancelled }));
        Assert.Equal(2, (await Rcp.HistoryAsync(all with { PartyId = Supplier })).Count);
    }

    [Fact]
    public async Task Ledger_Stays_Balanced_After_Many_Operations()
    {
        await CreditInvoiceAsync(TripVehicle);
        await Svc.Invoices.CreateAsync(new InvoiceForm { InDate = new DateOnly(2026, 11, 5), InTime = "09:00 AM", OutDate = new DateOnly(2026, 11, 5), OutTime = "11:59 PM", SalesPersonId = Seller, VehicleId = TripVehicle, Rate = 150, PaymentMode = InvoicePaymentMode.Cash });
        var r = (await Rcp.CreateAsync(Form(99.99m))).Value;
        Me.User = Db.AddUser(UserRole.Admin);
        await Rcp.CancelAsync(r, "test", 1);

        using var ctx = Db.NewContext();
        Assert.Equal(ctx.LedgerEntries.Sum(e => e.DebitPaise), ctx.LedgerEntries.Sum(e => e.CreditPaise));
        foreach (var g in ctx.LedgerEntries.ToList().GroupBy(e => e.VoucherId))
            Assert.Equal(g.Sum(e => e.DebitPaise), g.Sum(e => e.CreditPaise));
    }

    [Fact]
    public async Task FR_TXN_12_History_Loads_Supplier_Allocated_And_Employee_Receipts_Together()
    {
        var inv = await CreditInvoiceAsync(TripVehicle);
        Assert.True((await Rcp.CreateAsync(new ReceiptForm { PartyType = PartyType.Supplier, PartyId = Supplier, Amount = 150, InvoiceIds = [inv] })).Ok);
        Assert.True((await Svc.Payments.CreateAsync(new PaymentForm { AccountId = SystemAccounts.AdvanceSalary, SalesPersonId = Employee, Amount = 200, Mode = PaymentMode.Bank })).Ok);
        Assert.True((await Rcp.CreateAsync(new ReceiptForm { IsEmployee = true, SalesPersonId = Employee, Amount = 50, Mode = PaymentMode.Bank })).Ok);

        var rows = await Rcp.HistoryAsync(new ReceiptFilter(DateOnly.MinValue, DateOnly.MaxValue));
        Assert.Equal(2, rows.Count);
        Assert.Contains(rows, r => r.IsEmployee && r.PartyName == "Employee" && r.AmountPaise == 5000);
        Assert.Contains(rows, r => !r.IsEmployee && r.InvoicesPaid.Contains("1") && r.AmountPaise == 15000);
    }
}
