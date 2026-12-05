using WaterBilling.Services.Billing;
using Bunit;
using WaterBilling.Data.Entities;
using WaterBilling.Pages.Billing;

namespace WaterBilling.Tests.Ui;

// Module 5 of the final design: the Sales Invoice screen.
public class SalesInvoiceUiTests : UiTest
{
    [Fact]
    public async Task SI_10_Typing_The_Vehicle_Code_Fills_Name_Supplier_Capacity_Rate_And_Amount()
    {
        await SupplierWithVehicleAsync();
        var page = RenderComponent<SalesInvoice>();

        page.Find("#vcode").Change("a2");   // any letter case

        page.WaitForAssertion(() => Assert.Contains("Found in Vehicle Master", page.Markup));
        Assert.Contains("value=\"Kaveri Tankers\"", page.Markup);
        Assert.Contains("value=\"24,000\"", page.Markup);
        Assert.Contains("value=\"129.68\"", page.Markup);
        Assert.Equal("129.68", page.Find("input[aria-label=Amount]").GetAttribute("value"));
        Assert.DoesNotContain("Trip*", page.Markup);   // Capacity replaces Trip
    }

    [Fact]
    public async Task SI_11_Unknown_Code_Says_So_And_Save_Stays_Off()
    {
        await SupplierWithVehicleAsync();
        var page = RenderComponent<SalesInvoice>();

        page.Find("#vcode").Change("ZZ9");

        Assert.Contains("No active vehicle with code ZZ9", page.Markup);
        Assert.True(page.FindAll("button").First(b => b.TextContent.Trim() == "Save").HasAttribute("disabled"));
    }

    [Fact]
    public async Task SI_12_Save_Stores_The_Invoice_With_Its_Trip_Times()
    {
        await SupplierWithVehicleAsync();
        var page = RenderComponent<SalesInvoice>();
        page.Find("#vcode").Change("A2");
        page.Find("#intime").Change("11:05 AM");
        page.Find("#outtime").Change("11:15 AM");

        FillTimes(page); page.FindAll("button").First(b => b.TextContent.Trim() == "Save").Click();

        page.WaitForAssertion(() => Assert.Contains("saved for ₹129.68", page.Markup));
        using var db = Db.NewContext();
        var inv = db.Invoices.Single();
        Assert.NotNull(inv.InTimeUtc);
        Assert.Equal((InvoicePaymentMode.Credit, 0L), (inv.PaymentMode, inv.AllocatedPaise));   // saved as Not paid
        Assert.Contains("Not paid until a receipt is recorded", page.Markup);
        Assert.Equal(24000, inv.CapacityLitres);
    }

    [Fact]
    public async Task SI_21_New_Invoice_Starts_Each_Meter_From_The_Previous_End_Reading()
    {
        await SupplierWithVehicleAsync();
        var page = RenderComponent<SalesInvoice>();
        Assert.Equal("", page.Find("input[aria-label='Meter 1 start']").GetAttribute("value") ?? "");
        page.Find("#vcode").Change("A2");
        page.Find("input[aria-label='Meter 1 start']").Change("28451.2");
        page.Find("input[aria-label='Meter 1 end']").Change("28463.2");
        FillTimes(page); page.FindAll("button").First(b => b.TextContent.Trim() == "Save").Click();
        page.WaitForAssertion(() => Assert.Contains("saved", page.Markup));

        // The next invoice: Meter 1 starts at 28463.2 by itself; meters 2 and 3 stay empty.
        page.WaitForAssertion(() => Assert.Equal("28463.2", page.Find("input[aria-label='Meter 1 start']").GetAttribute("value")));
        Assert.Equal("", page.Find("input[aria-label='Meter 2 start']").GetAttribute("value") ?? "");
        Assert.Contains("Meter 1: invoice 1", page.Find("#meternote").TextContent);

        // A trip that does not use meter 1 still saves (its carried-on start is not sent alone).
        page.Find("#vcode").Change("A2");
        FillTimes(page); page.FindAll("button").First(b => b.TextContent.Trim() == "Save").Click();
        page.WaitForAssertion(() => Assert.Contains("Invoice 2 saved", page.Markup));
        Assert.Equal("28463.2", page.Find("input[aria-label='Meter 1 start']").GetAttribute("value"));

        // Using it again: type only the end reading.
        page.Find("#vcode").Change("A2");
        page.Find("input[aria-label='Meter 1 end']").Change("28475.0");
        FillTimes(page); page.FindAll("button").First(b => b.TextContent.Trim() == "Save").Click();
        page.WaitForAssertion(() => Assert.Contains("Invoice 3 saved", page.Markup));
        using var db = Db.NewContext();
        var third = db.Invoices.Single(i => i.DisplayNo == "3");
        Assert.Equal((284632L, 284750L), (third.Meter1StartTenths!.Value, third.Meter1EndTenths!.Value));
        Assert.Null(db.Invoices.Single(i => i.DisplayNo == "2").Meter1StartTenths);
    }

    [Fact]
    public async Task MTR_10_Edit_Meter_Readings_On_A_Saved_Invoice_Updates_The_Next_One()
    {
        await SupplierWithVehicleAsync();
        var ravi = Db.AddSalesPerson("Ravi");
        foreach (var (st, en) in new[] { (100.0m, 110.0m), (110.0m, 125.5m) })
            Assert.True((await S.Invoices.CreateAsync(new InvoiceForm { InDate = new DateOnly(2026, 11, 5), InTime = "09:00 AM", OutDate = new DateOnly(2026, 11, 5), OutTime = "11:59 PM", VehicleId = Db.NewContext().Vehicles.Single().Id, Rate = 129.68m, SalesPersonId = ravi,
                                                                       Meter1Start = st, Meter1End = en })).Ok);
        var page = RenderComponent<SalesInvoice>();
        page.FindAll("button").First(b => b.TextContent.Contains("Previous")).Click();   // invoice 2
        page.FindAll("button").First(b => b.TextContent.Contains("Previous")).Click();   // invoice 1
        page.WaitForAssertion(() => Assert.Equal("1", page.Find("#invno").GetAttribute("value")));
        Assert.True(page.Find("input[aria-label='Meter 1 end']").HasAttribute("readonly"));

        page.FindAll("button").Single(b => b.TextContent.Contains("Edit meter readings")).Click();
        Assert.False(page.Find("input[aria-label='Meter 1 end']").HasAttribute("readonly"));
        page.Find("input[aria-label='Meter 1 end']").Change("108.5");
        Assert.Equal("8.5", page.Find("input[aria-label='Meter 1 volume']").GetAttribute("value"));
        page.Find("#mreason").Input("Misread the dial");
        page.FindAll("button").Single(b => b.TextContent.Contains("Save meter readings")).Click();

        page.WaitForAssertion(() => Assert.Contains("Meter readings of invoice 1 saved. Also updated: invoice 2, Meter 1 start: 110.0 → 108.5", page.Markup));
        Assert.Equal("108.5", page.Find("input[aria-label='Meter 1 end']").GetAttribute("value"));
        Assert.True(page.Find("input[aria-label='Meter 1 end']").HasAttribute("readonly"));   // back to read-only

        page.FindAll("button").First(b => b.TextContent.Trim().StartsWith("Next")).Click();   // invoice 2 shows the new start
        page.WaitForAssertion(() => Assert.Equal("108.5", page.Find("input[aria-label='Meter 1 start']").GetAttribute("value")));
        Assert.Equal("17.0", page.Find("input[aria-label='Meter 1 volume']").GetAttribute("value"));
    }

    [Fact]
    public async Task MTR_11_A_Refused_Correction_Is_Explained_And_Nothing_Changes()
    {
        await SupplierWithVehicleAsync();
        var ravi = Db.AddSalesPerson("Ravi");
        var vehicle = Db.NewContext().Vehicles.Single().Id;
        await S.Invoices.CreateAsync(new InvoiceForm { InDate = new DateOnly(2026, 11, 5), InTime = "09:00 AM", OutDate = new DateOnly(2026, 11, 5), OutTime = "11:59 PM", VehicleId = vehicle, Rate = 129.68m, SalesPersonId = ravi, Meter1Start = 100m, Meter1End = 110m });
        await S.Invoices.CreateAsync(new InvoiceForm { InDate = new DateOnly(2026, 11, 5), InTime = "09:00 AM", OutDate = new DateOnly(2026, 11, 5), OutTime = "11:59 PM", VehicleId = vehicle, Rate = 129.68m, SalesPersonId = ravi, Meter1Start = 110m, Meter1End = 120m });
        var page = RenderComponent<SalesInvoice>();
        page.FindAll("button").First(b => b.TextContent.Contains("Previous")).Click();
        page.FindAll("button").First(b => b.TextContent.Contains("Previous")).Click();
        page.WaitForAssertion(() => Assert.Equal("1", page.Find("#invno").GetAttribute("value")));
        page.FindAll("button").Single(b => b.TextContent.Contains("Edit meter readings")).Click();
        page.Find("input[aria-label='Meter 1 end']").Change("130");
        page.Find("#mreason").Input("test");
        page.FindAll("button").Single(b => b.TextContent.Contains("Save meter readings")).Click();

        page.WaitForAssertion(() => Assert.Contains("above the end reading of invoice 2", page.Markup));
        Assert.NotNull(page.Find("#meteredit"));                       // still editing, so it can be fixed
        using var db = Db.NewContext();
        Assert.Equal(1100L, db.Invoices.Single(i => i.DisplayNo == "1").Meter1EndTenths);
    }

    [Fact]
    public void SI_22_Trip_Dates_Default_To_Todays_Business_Date()
    {
        var page = RenderComponent<SalesInvoice>();
        var today = S.Invoices.BusinessDate().ToString("yyyy-MM-dd");
        page.WaitForAssertion(() => Assert.Equal(today, page.Find("#indate").GetAttribute("value")));
        Assert.Equal(today, page.Find("#outdate").GetAttribute("value"));
    }

    [Fact]
    public async Task SI_16_Payment_Mode_Cash_Or_Credit_Must_Be_Chosen()
    {
        await SupplierWithVehicleAsync();
        var page = RenderComponent<SalesInvoice>();
        page.Find("#vcode").Change("A2");
        Assert.Equal(["Choose Cash or Credit", "Cash (paid now)", "Credit (pay later by receipt)"], page.FindAll("#mode option").Select(o => o.TextContent));
        Assert.True(page.FindAll("button").First(b => b.TextContent.Trim() == "Save").HasAttribute("disabled"));   // no default

        page.Find("#mode").Change("Cash");
        Assert.False(page.FindAll("button").First(b => b.TextContent.Trim() == "Save").HasAttribute("disabled"));
        Assert.Contains("Paid now: no receipt needed.", page.Markup);
    }

    [Fact]
    public async Task SI_26_Cash_Invoice_Is_Paid_At_Once_And_Never_Waits_For_A_Receipt()
    {
        var (supplier, _) = await SupplierWithVehicleAsync();
        var page = RenderComponent<SalesInvoice>();
        page.Find("#vcode").Change("A2");
        page.Find("#mode").Change("Cash");
        FillTimes(page); page.FindAll("button").First(b => b.TextContent.Trim() == "Save").Click();

        page.WaitForAssertion(() => Assert.Contains("Invoice 1 saved for ₹129.68: Cash, paid.", page.Markup));
        using (var db = Db.NewContext())
        {
            var inv = db.Invoices.Single();
            Assert.Equal((InvoicePaymentMode.Cash, InvoiceStatus.Paid, 12968L), (inv.PaymentMode, inv.Status, inv.AllocatedPaise));
            Assert.Equal(12968, db.LedgerEntries.Where(e => e.AccountId == SystemAccounts.Cash).Sum(e => e.DebitPaise - e.CreditPaise));   // in the cash drawer
        }
        Assert.Empty(await S.Receipts.PendingInvoicesAsync(PartyType.Supplier, supplier));                 // nothing to receive
        Assert.Equal("", page.Find("#mode").GetAttribute("value") ?? "");                                   // next invoice: choose again

        page.FindAll("button").First(b => b.TextContent.Contains("Previous")).Click();
        page.WaitForAssertion(() => Assert.Equal("Paid", page.Find("#paystatus").TextContent.Trim()));
        Assert.Equal("Cash", page.Find("#mode").GetAttribute("value"));
    }

    [Fact]
    public async Task SI_27_Credit_Invoice_Is_Not_Paid_And_Waits_For_A_Receipt()
    {
        var (supplier, _) = await SupplierWithVehicleAsync();
        var page = RenderComponent<SalesInvoice>();
        page.Find("#vcode").Change("A2");
        page.Find("#mode").Change("Credit");
        FillTimes(page); page.FindAll("button").First(b => b.TextContent.Trim() == "Save").Click();

        page.WaitForAssertion(() => Assert.Contains("Invoice 1 saved for ₹129.68: Credit, Not paid until a receipt is recorded.", page.Markup));
        var pending = await S.Receipts.PendingInvoicesAsync(PartyType.Supplier, supplier);
        Assert.Equal("1", pending.Single().DisplayNo);
        Assert.True((await S.Receipts.CreateAsync(new WaterBilling.Services.Accounts.ReceiptForm { PartyId = supplier, Amount = 129.68m, InvoiceIds = [pending.Single().Id] })).Ok);
        using var db = Db.NewContext();
        Assert.Equal(InvoiceStatus.Paid, db.Invoices.Single().Status);
    }

    [Fact]
    public async Task SI_17_Saved_Invoice_Shows_Not_Paid_Then_Paid_After_A_Receipt()
    {
        var (supplier, _) = await SupplierWithVehicleAsync();
        var page = RenderComponent<SalesInvoice>();
        page.Find("#vcode").Change("A2");
        FillTimes(page); page.FindAll("button").First(b => b.TextContent.Trim() == "Save").Click();
        page.WaitForAssertion(() => Assert.Contains("saved", page.Markup));

        page.FindAll("button").First(b => b.TextContent.Contains("Previous")).Click();
        page.WaitForAssertion(() => Assert.Equal("Not paid", page.Find("#paystatus").TextContent.Trim()));

        var id = Db.NewContext().Invoices.Single().Id;
        Assert.True((await S.Receipts.CreateAsync(new WaterBilling.Services.Accounts.ReceiptForm { PartyId = supplier, Amount = 129.68m, InvoiceIds = [id] })).Ok);
        page.FindAll("button").First(b => b.TextContent.Contains("New invoice")).Click();
        page.FindAll("button").First(b => b.TextContent.Contains("Previous")).Click();
        page.WaitForAssertion(() => Assert.Equal("Paid", page.Find("#paystatus").TextContent.Trim()));
        Assert.Contains("pill-ok", page.Find("#paystatus").ClassName);
    }

    [Fact]
    public async Task SI_13_Previous_Shows_The_Last_Invoice_Read_Only_With_View_And_Edit()
    {
        await SupplierWithVehicleAsync();
        var id = (await S.Invoices.CreateAsync(new() { InDate = new DateOnly(2026, 11, 5), InTime = "09:00 AM", OutDate = new DateOnly(2026, 11, 5), OutTime = "11:59 PM", VehicleId = Db.NewContext().Vehicles.Single().Id, Rate = 129.68m })).Value;
        var no = (await S.Invoices.GetAsync(id))!.DisplayNo;
        var page = RenderComponent<SalesInvoice>();

        page.FindAll("button").First(b => b.TextContent.Contains("Previous")).Click();

        page.WaitForAssertion(() => Assert.Contains($"Showing saved invoice <b>{no}</b>", page.Markup));
        Assert.Contains($"href=\"/invoices/{id}\"", page.Markup);
        Assert.Contains($"href=\"/invoices/{id}/edit\"", page.Markup);
        Assert.True(page.Find("#vcode").HasAttribute("readonly"));
        Assert.DoesNotContain(">Save<", page.Markup.Replace(" ", ""));
    }

    [Fact]
    public async Task SI_14_Search_Opens_An_Invoice_And_New_Invoice_Goes_Back()
    {
        await SupplierWithVehicleAsync();
        var vehicle = Db.NewContext().Vehicles.Single().Id;
        var first = (await S.Invoices.CreateAsync(new() { InDate = new DateOnly(2026, 11, 5), InTime = "09:00 AM", OutDate = new DateOnly(2026, 11, 5), OutTime = "11:59 PM", VehicleId = vehicle, Rate = 129.68m })).Value;
        await S.Invoices.CreateAsync(new() { InDate = new DateOnly(2026, 11, 5), InTime = "09:00 AM", OutDate = new DateOnly(2026, 11, 5), OutTime = "11:59 PM", VehicleId = vehicle, Rate = 129.68m });
        var no = (await S.Invoices.GetAsync(first))!.DisplayNo;
        var page = RenderComponent<SalesInvoice>();

        page.Find("input[aria-label='Find invoice']").Change(no);
        page.FindAll("button").First(b => b.TextContent.Trim() == "Search").Click();
        page.WaitForAssertion(() => Assert.Contains($"Showing saved invoice <b>{no}</b>", page.Markup));

        page.FindAll("button").First(b => b.TextContent.Contains("New invoice")).Click();
        page.WaitForAssertion(() => Assert.DoesNotContain("Showing saved invoice", page.Markup));
        Assert.False(page.Find("#vcode").HasAttribute("readonly"));
    }

    [Fact]
    public void SI_15_Search_For_A_Missing_Number_Says_So()
    {
        var page = RenderComponent<SalesInvoice>();

        page.Find("input[aria-label='Find invoice']").Change("99999");
        page.FindAll("button").First(b => b.TextContent.Trim() == "Search").Click();

        page.WaitForAssertion(() => Assert.Contains("No invoice numbered 99999", page.Markup));
    }

    [Fact]
    public async Task MTR_14_New_Invoice_Start_Is_Locked_After_The_First_Trip_And_Admin_Can_Unlock_For_A_Replaced_Meter()
    {
        await SupplierWithVehicleAsync();
        var page = RenderComponent<SalesInvoice>();
        page.WaitForAssertion(() => page.Find("input[aria-label='Meter 1 start']"));
        Assert.False(page.Find("input[aria-label='Meter 1 start']").HasAttribute("readonly"));   // first trip: typed
        page.Find("#vcode").Change("A2");
        page.Find("input[aria-label='Meter 1 start']").Change("100.0");
        page.Find("input[aria-label='Meter 1 end']").Change("110.0");
        FillTimes(page); page.FindAll("button").First(b => b.TextContent.Trim() == "Save").Click();
        page.WaitForAssertion(() => Assert.Contains("Invoice 1 saved", page.Markup));

        page.WaitForAssertion(() => Assert.True(page.Find("input[aria-label='Meter 1 start']").HasAttribute("readonly")));
        Assert.Equal("110.0", page.Find("input[aria-label='Meter 1 start']").GetAttribute("value"));
        Assert.False(page.Find("input[aria-label='Meter 2 start']").HasAttribute("readonly"));   // meter 2 never used yet
        Assert.Contains("Start readings are locked", page.Find("#meternote").TextContent);

        page.Find("#newreplaced").Change(true);                                                   // Admin login in this test class
        Assert.False(page.Find("input[aria-label='Meter 1 start']").HasAttribute("readonly"));
        page.Find("#vcode").Change("A2");
        page.Find("input[aria-label='Meter 1 start']").Change("0.0");
        page.Find("input[aria-label='Meter 1 end']").Change("5.0");
        page.Find("#newreplacedwhy").Change("Meter 1 replaced");
        FillTimes(page); page.FindAll("button").First(b => b.TextContent.Trim() == "Save").Click();
        page.WaitForAssertion(() => Assert.Contains("Invoice 2 saved", page.Markup));
        using var db = Db.NewContext();
        Assert.Equal((0L, 50L), (db.Invoices.Single(i => i.DisplayNo == "2").Meter1StartTenths!.Value, db.Invoices.Single(i => i.DisplayNo == "2").Meter1EndTenths!.Value));
        Assert.Contains(db.ActivityLogs, l => l.Action == "INVOICE_METER_REPLACED" && l.Reason == "Meter 1 replaced");
    }

    [Fact]
    public async Task SI_23_Rate_Can_Be_Changed_For_This_Trip_Only_With_A_Reason()
    {
        await SupplierWithVehicleAsync();                                   // Vehicle Master rate 129.68
        var page = RenderComponent<SalesInvoice>();
        page.Find("#vcode").Change("A2");
        page.Find("#changerate").Click();
        page.Find("#trate").Input("100");
        Assert.Equal("100.00", page.Find("#rate").GetAttribute("value"));
        Assert.Contains("Vehicle Master rate stays ₹129.68", page.Markup);

        FillTimes(page); page.FindAll("button").First(b => b.TextContent.Trim() == "Save").Click();
        page.WaitForAssertion(() => Assert.Contains("reason", page.Find(".alert").TextContent));   // a reason is required

        page.Find("#treason").Input("Festival discount");
        page.FindAll("button").First(b => b.TextContent.Trim() == "Save").Click();
        page.WaitForAssertion(() => Assert.Contains("Invoice 1 saved for ₹100.00", page.Markup));

        using var db = Db.NewContext();
        Assert.Equal((10000L, RateSource.Overridden), (db.Invoices.Single().RatePaise, db.Invoices.Single().RateSource));
        Assert.Equal(12968L, db.Vehicles.Single().RatePaise);            // the vehicle's rate for future trips is unchanged
        Assert.Contains(db.ActivityLogs, l => l.Action == "INVOICE_RATE_OVERRIDDEN" && l.Reason == "Festival discount");
        Assert.Empty(page.FindAll("#rateover"));                            // the next invoice starts without the one-trip rate
        page.Find("#vcode").Change("A2");
        Assert.Equal("129.68", page.Find("#rate").GetAttribute("value"));    // ...and from the vehicle rate again
    }

    [Fact]
    public async Task SI_24_Save_Without_In_And_Out_Time_Is_Refused()
    {
        await SupplierWithVehicleAsync();
        var page = RenderComponent<SalesInvoice>();
        page.Find("#vcode").Change("A2");
        page.Find("#mode").Change("Credit");
        page.FindAll("button").First(b => b.TextContent.Trim() == "Save").Click();

        page.WaitForAssertion(() => Assert.Contains("In Time is required", page.Markup));
        Assert.Empty(Db.NewContext().Invoices);
    }

    [Fact]
    public async Task SI_25_End_Readings_Start_At_The_Last_End_And_Unchanged_Meters_Are_Not_Counted()
    {
        await SupplierWithVehicleAsync();
        var ravi = Db.AddSalesPerson("Ravi");
        var vehicle = Db.NewContext().Vehicles.Single().Id;
        await S.Invoices.CreateAsync(new InvoiceForm { InDate = new DateOnly(2026, 11, 5), InTime = "09:00 AM", OutDate = new DateOnly(2026, 11, 5), OutTime = "09:30 AM",
            VehicleId = vehicle, Rate = 129.68m, SalesPersonId = ravi, Meter1Start = 28451.2m, Meter1End = 28463.2m, Meter2Start = 500m, Meter2End = 510m });
        var page = RenderComponent<SalesInvoice>();

        page.WaitForAssertion(() => Assert.Equal("28463.2", page.Find("input[aria-label='Meter 1 end']").GetAttribute("value")));
        Assert.Equal("510.0", page.Find("input[aria-label='Meter 2 end']").GetAttribute("value"));
        Assert.Equal("0.0", page.Find("input[aria-label='Meter 1 volume']").GetAttribute("value"));

        page.Find("#vcode").Change("A2");
        page.Find("input[aria-label='Meter 1 end']").Change("28470.5");   // only meter 1 used; meter 2 left as it was
        FillTimes(page); page.FindAll("button").First(b => b.TextContent.Trim() == "Save").Click();
        page.WaitForAssertion(() => Assert.Contains("Invoice 2 saved", page.Markup));

        using var db = Db.NewContext();
        var second = db.Invoices.Single(i => i.DisplayNo == "2");
        Assert.Equal((284632L, 284705L), (second.Meter1StartTenths!.Value, second.Meter1EndTenths!.Value));
        Assert.Null(second.Meter2StartTenths);                               // meter 2 not counted on this trip
        Assert.Equal(73L, second.VolumeTenths);
    }

    // In and Out Time and the Payment Mode are required: fill them where a test does not set its own.
    private static void FillTimes(IRenderedComponent<SalesInvoice> page)
    {
        if (string.IsNullOrEmpty(page.Find("#intime").GetAttribute("value"))) page.Find("#intime").Change("09:00 AM");
        if (string.IsNullOrEmpty(page.Find("#outtime").GetAttribute("value"))) page.Find("#outtime").Change("11:59 PM");
        // Payment Mode is required (client, 30/11/2026): Credit unless the test chose one.
        if (page.FindAll("select#mode").Count == 1 && string.IsNullOrEmpty(page.Find("#mode").GetAttribute("value"))) page.Find("#mode").Change("Credit");
    }

    [Fact]
    public async Task SI_28_Typing_Vehicle_Code_OnInput_Enables_Save_Immediately()
    {
        await SupplierWithVehicleAsync();
        var page = RenderComponent<SalesInvoice>();

        page.Find("#mode").Change("Cash");
        page.Find("#vcode").Input("A2");

        page.WaitForAssertion(() => Assert.Contains("Found in Vehicle Master", page.Markup));
        Assert.False(page.FindAll("button").First(b => b.TextContent.Trim() == "Save").HasAttribute("disabled"));
        FillTimes(page);
        page.FindAll("button").First(b => b.TextContent.Trim() == "Save").Click();
        page.WaitForAssertion(() => Assert.Contains("Invoice 1 saved for ₹129.68: Cash, paid.", page.Markup));
    }
}
