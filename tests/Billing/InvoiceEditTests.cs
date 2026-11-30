using Microsoft.EntityFrameworkCore;
using WaterBilling.Data.Entities;
using WaterBilling.Services.Accounts;
using WaterBilling.Services.Billing;
using WaterBilling.Services.Ledger;

namespace WaterBilling.Tests.Billing;

// Module 6 (final design): Invoice Display search and the Edit flow.
// Edit (client request, Nov 2026): saved on the SAME invoice (same number). The ledger is still never
// changed in place: the old posting is reversed and the corrected one is posted (CLAUDE.md principle 1).
public class InvoiceEditTests : BillingFixture
{
    private InvoiceService Inv => Svc.Invoices;
    private static readonly DateOnly Day = new(2026, 11, 5);

    private async Task<long> Credit(string inTime = "10:05 AM") =>
        (await Inv.CreateAsync(new InvoiceForm { OutDate = Day, OutTime = "11:59 PM", SalesPersonId = Seller, VehicleId = TripVehicle, Rate = 150, PaymentMode = InvoicePaymentMode.Credit,
                                                 InDate = Day, InTime = inTime })).Value;

    private async Task<InvoiceRevision> RevisionFor(long id)
    {
        var d = (await Inv.GetAsync(id))!;
        return new InvoiceRevision { EditedBySalesPersonId = Seller, CapacityLitres = d.CapacityLitres, Rate = d.RatePaise / 100m,
                                     InDate = Day, InTime = "10:05 AM", OutDate = Day, OutTime = "11:59 PM", Version = d.Version };
    }

    [Fact]
    public async Task FR_INV_11_Edit_Is_Saved_On_The_Same_Invoice_With_The_Same_Number()
    {
        var id = await Credit();
        var r = await RevisionFor(id);
        (r.Rate, r.CapacityLitres, r.OutDate, r.OutTime) = (175m, 13000, Day, "10:30 AM");

        var result = await Inv.ReviseAsync(id, r);

        Assert.True(result.Ok, result.Error);
        Assert.Equal(id, result.Value);
        var edited = (await Inv.GetAsync(id))!;
        Assert.Equal(("1", InvoiceStatus.Posted, 17500L, 13000), (edited.DisplayNo, edited.Status, edited.AmountPaise, edited.CapacityLitres));
        Assert.Equal("10:30 AM", Services.Common.IndianTime.FormatTime(edited.OutTimeUtc!.Value));
        Assert.Equal("Ravi", edited.CreatedBy);              // Created by stays the original maker
        Assert.Equal("2", await Inv.PeekNextNumberAsync());  // no invoice number used up
        using var db = Db.NewContext();
        Assert.Equal(1, db.Invoices.Count());
    }

    [Fact]
    public async Task FR_LED_01_Edit_Keeps_The_Ledger_Balanced_And_Never_Changes_Old_Lines()
    {
        var id = await Credit();
        using (var db = Db.NewContext())
        {
            var linesBefore = await db.LedgerEntries.CountAsync();
            var oldLines = await db.LedgerEntries.OrderBy(l => l.Id).Select(l => new { l.Id, l.DebitPaise, l.CreditPaise }).ToListAsync();
            var r = await RevisionFor(id);
            r.Rate = 200m;
            Assert.True((await Inv.ReviseAsync(id, r)).Ok);

            using var after = Db.NewContext();
            Assert.Equal(linesBefore + 4, await after.LedgerEntries.CountAsync());   // reversal (2) + corrected posting (2)
            Assert.Equal(oldLines, await after.LedgerEntries.Where(l => l.Id <= oldLines.Last().Id).OrderBy(l => l.Id)
                .Select(l => new { l.Id, l.DebitPaise, l.CreditPaise }).ToListAsync());   // old lines untouched
            Assert.Equal(await after.LedgerEntries.SumAsync(l => l.DebitPaise), await after.LedgerEntries.SumAsync(l => l.CreditPaise));
            var supplierDr = await after.LedgerEntries.Where(l => l.SupplierId == Supplier).SumAsync(l => l.DebitPaise - l.CreditPaise);
            Assert.Equal(20000, supplierDr);                                           // owes the corrected amount only
            var corrected = await after.Vouchers.SingleAsync(v => v.Id == after.Invoices.Single().VoucherId);
            Assert.Equal((VoucherType.Journal, Day), (corrected.Type, corrected.ValueDate));   // JV, dated like the invoice
        }
    }

    [Fact]
    public async Task Edit_Keeps_Receipts_On_The_Invoice_And_Refuses_A_Lower_Amount()
    {
        var id = await Credit();
        Assert.True((await Svc.Receipts.CreateAsync(new ReceiptForm { PartyId = Supplier, Amount = 150, InvoiceIds = [id] })).Ok);   // paid in full

        var lower = await RevisionFor(id);
        lower.Rate = 80m;
        var refused = await Inv.ReviseAsync(id, lower);
        Assert.False(refused.Ok);
        Assert.Contains("cannot be lower", refused.Error);

        var r = await RevisionFor(id);
        r.Rate = 150m; r.CapacityLitres = 15000;
        Assert.True((await Inv.ReviseAsync(id, r)).Ok);
        var same = (await Inv.GetAsync(id))!;
        Assert.Equal((15000L, InvoiceStatus.Paid), (same.AllocatedPaise, same.Status));
        Assert.Single(await Svc.InvoiceSearch.ReceiptsForAsync(id));
    }

    [Fact]
    public async Task Edit_Needs_A_Salesperson_On_The_Sales_Login_A_Change_And_The_Current_Version()
    {
        var id = await Credit();
        var r = await RevisionFor(id);

        Assert.Contains("Nothing was changed", (await Inv.ReviseAsync(id, r)).Error);
        r.Rate = 175m; r.EditedBySalesPersonId = null;
        Assert.Contains("which salesperson is editing", (await Inv.ReviseAsync(id, r)).Error);
        r.EditedBySalesPersonId = Seller; r.Version = 99;
        Assert.Contains("changed by someone else", (await Inv.ReviseAsync(id, r)).Error);
    }

    [Fact]
    public async Task Edit_Refuses_A_Cancelled_Invoice_And_Out_Before_In()
    {
        var id = await Credit();
        var r = await RevisionFor(id);
        (r.OutDate, r.OutTime) = (Day, "09:00 AM");
        Assert.Contains("Out Time cannot be before In Time", (await Inv.ReviseAsync(id, r)).Error);

        var d = (await Inv.GetAsync(id))!;
        Assert.True((await Inv.CancelAsync(id, "wrong vehicle", d.Version)).Ok);
        var again = await RevisionFor(id);
        again.Rate = 175m;
        Assert.Contains("cancelled and cannot be edited", (await Inv.ReviseAsync(id, again)).Error);

        var noTimes = await RevisionFor(id);
        (noTimes.OutDate, noTimes.OutTime) = (null, null);
        var fresh = await Credit();
        var f = await RevisionFor(fresh);
        (f.OutDate, f.OutTime, f.Rate) = (null, null, 175m);
        Assert.Contains("Out Time is required", (await Inv.ReviseAsync(fresh, f)).Error);
    }

    [Fact]
    public async Task Edit_Is_Recorded_In_The_Activity_Log_With_Who_And_Before_After()
    {
        var id = await Credit();
        var r = await RevisionFor(id);
        r.Rate = 175m;
        await Inv.ReviseAsync(id, r);

        using var db = Db.NewContext();
        var log = await db.ActivityLogs.SingleAsync(l => l.Action == "INVOICE_EDITED");
        Assert.Contains("Ravi", log.Reason);
        Assert.Contains("15000", log.BeforeJson);
        Assert.Contains("17500", log.AfterJson);
    }

    [Fact]
    public async Task Cash_Invoice_Edit_And_Cancel_Keep_The_Cash_Drawer_Right()
    {
        var id = (await Inv.CreateAsync(new InvoiceForm { InDate = Day, InTime = "09:00 AM", OutDate = Day, OutTime = "09:30 AM",
            SalesPersonId = Seller, VehicleId = TripVehicle, Rate = 150, PaymentMode = InvoicePaymentMode.Cash })).Value;
        long Cash() { using var db = Db.NewContext(); return db.LedgerEntries.Where(e => e.AccountId == SystemAccounts.Cash).Sum(e => e.DebitPaise - e.CreditPaise); }
        Assert.Equal(15000, Cash());

        var r = await RevisionFor(id);
        r.Rate = 175m;
        Assert.True((await Inv.ReviseAsync(id, r)).Ok);
        var edited = (await Inv.GetAsync(id))!;
        Assert.Equal((InvoiceStatus.Paid, 17500L, 17500L), (edited.Status, edited.AmountPaise, edited.AllocatedPaise));
        Assert.Equal(17500, Cash());                                         // the extra ₹25 was taken in cash

        Assert.True((await Inv.CancelAsync(id, "Wrong vehicle", edited.Version)).Ok);
        Assert.Equal(0, Cash());                                             // cash given back
        using var check = Db.NewContext();
        Assert.Equal(check.LedgerEntries.Sum(e => e.DebitPaise), check.LedgerEntries.Sum(e => e.CreditPaise));
    }

    // ---- Invoice Display search ----
    [Fact]
    public async Task ID_01_Search_By_Number_Vehicle_Status_And_In_Time_Range()
    {
        var morning = await Credit("09:30 AM");
        var noon = await Credit("12:10 PM");
        var cash = (await Inv.CreateAsync(new InvoiceForm { OutDate = Day, OutTime = "11:59 PM", SalesPersonId = Seller, VehicleId = VolumeVehicle, Rate = 129.68m,
                                                           PaymentMode = InvoicePaymentMode.Cash, InDate = Day, InTime = "05:45 PM" })).Value;
        var all = new InvoiceFilter(Day, Day);
        var search = Svc.InvoiceSearch;

        Assert.Equal(3, (await search.SearchAsync(all)).Count);
        var noonNo = (await Inv.GetAsync(noon))!.DisplayNo;
        Assert.Equal(noon, Assert.Single(await search.SearchAsync(all with { Text = noonNo, SearchIn = InvoiceSearchIn.InvoiceNumber })).Id);
        Assert.Equal(cash, Assert.Single(await search.SearchAsync(all with { Text = "tn67c", SearchIn = InvoiceSearchIn.VehicleNumber })).Id);
        Assert.Equal(cash, Assert.Single(await search.SearchAsync(all with { Status = PayState.Paid })).Id);
        Assert.Equal(2, (await search.SearchAsync(all with { Status = PayState.NotPaid })).Count);
        var range = await search.SearchAsync(all with { TimeFrom = new TimeOnly(9, 0), TimeTo = new TimeOnly(12, 0) });
        Assert.Equal(morning, Assert.Single(range).Id);
    }

    [Fact]
    public async Task ID_02_Paid_Status_Lists_The_Receipt_That_Paid_It()
    {
        var id = await Credit();
        await Svc.Receipts.CreateAsync(new ReceiptForm { PartyId = Supplier, Amount = 150 });

        var row = Assert.Single(await Svc.InvoiceSearch.SearchAsync(new InvoiceFilter(Day, Day)));
        Assert.Equal(PayState.Paid, row.State);
        var receipt = Assert.Single(await Svc.InvoiceSearch.ReceiptsForAsync(id));
        Assert.Equal((15000L, 15000L, "Sangeetha Water Supply"), (receipt.ReceiptAmountPaise, receipt.PaidToThisInvoicePaise, receipt.ReceivedFrom));
        Assert.Equal(receipt.ReceiptNo, Assert.Single(row.ReceiptNos));
    }
}
