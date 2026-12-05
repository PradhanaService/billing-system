using Microsoft.EntityFrameworkCore;
using WaterBilling.Data.Entities;
using WaterBilling.Services.Accounts;
using WaterBilling.Services.Ledger;
using WaterBilling.Tests.Billing;

namespace WaterBilling.Tests.Accounts;

public class EmployeeAdvanceTests : BillingFixture
{
    [Fact]
    public async Task FR_TXN_14_Salary_Advance_And_Repayment_Keep_Separate_Employee_Ledger_Balance()
    {
        var paid = await Svc.Payments.CreateAsync(new PaymentForm
        {
            AccountId = SystemAccounts.AdvanceSalary,
            SalesPersonId = Employee,
            Amount = 30000,
            Mode = PaymentMode.Bank,
        });

        Assert.True(paid.Ok, paid.Error);
        Assert.Equal(3000000, await Svc.EmployeeAdvances.GetBalanceAsync());

        var received = await Svc.Receipts.CreateAsync(new ReceiptForm
        {
            IsEmployee = true,
            SalesPersonId = Employee,
            Amount = 10000,
            Mode = PaymentMode.Bank,
        });

        Assert.True(received.Ok, received.Error);
        Assert.Equal(2000000, await Svc.EmployeeAdvances.GetBalanceAsync());
        var person = Assert.Single(await Svc.EmployeeAdvances.EmployeesWithBalanceAsync());
        Assert.Equal((Employee, "Employee", 2000000L), (person.EmployeeId, person.EmployeeName, person.BalancePaise));
        var history = await Svc.EmployeeAdvances.HistoryAsync(Employee);
        Assert.Equal(2, history.Count);
        Assert.Contains(history, row => row.Action == "Advance paid" && row.AmountPaise == 3000000);
        Assert.Contains(history, row => row.Action == "Repayment received" && row.AmountPaise == 1000000);

        var dashboard = await Svc.Dashboard.GetAsync();
        Assert.Equal(2000000, dashboard.AdvanceSalaryPaise);
    }

    [Fact]
    public async Task FR_TXN_14_Employee_Cannot_Repay_More_Than_Their_Open_Advance()
    {
        await Svc.Payments.CreateAsync(new PaymentForm
        {
            AccountId = SystemAccounts.AdvanceSalary,
            SalesPersonId = Employee,
            Amount = 500,
            Mode = PaymentMode.Bank,
        });

        var result = await Svc.Receipts.CreateAsync(new ReceiptForm
        {
            IsEmployee = true,
            SalesPersonId = Employee,
            Amount = 501,
            Mode = PaymentMode.Bank,
        });

        Assert.False(result.Ok);
        Assert.Contains("cannot be more", result.Error);
        Assert.Equal(50000, await Svc.EmployeeAdvances.GetBalanceAsync());
    }

    [Fact]
    public async Task FR_TXN_14_Cancelling_Advance_Payment_Uses_Append_Only_Reversal()
    {
        var payment = await Svc.Payments.CreateAsync(new PaymentForm
        {
            AccountId = SystemAccounts.AdvanceSalary,
            SalesPersonId = Employee,
            Amount = 250,
            Mode = PaymentMode.Bank,
        });
        var row = Assert.Single(await Svc.Payments.HistoryAsync(DateOnly.MinValue, DateOnly.MaxValue));

        Assert.True((await Svc.Payments.CancelAsync(payment.Value, "Entered twice", row.Version)).Ok);
        Assert.Equal(0, await Svc.EmployeeAdvances.GetBalanceAsync());
        Assert.Contains(await Svc.EmployeeAdvances.HistoryAsync(Employee), entry => entry.Action == "Reversal");
    }

    [Fact]
    public async Task FR_TXN_14_Employee_Name_Is_Retained_For_Advance_Ledger_History()
    {
        var payment = await Svc.Payments.CreateAsync(new PaymentForm
        {
            AccountId = SystemAccounts.AdvanceSalary,
            SalesPersonId = Employee,
            Amount = 100,
            Mode = PaymentMode.Bank,
        });
        Assert.True(payment.Ok, payment.Error);

        using (var ctx = Db.NewContext())
        {
            var person = await ctx.SalesPersons.SingleAsync(p => p.Id == Employee);
            person.Status = RecordStatus.Inactive;
            person.DeletedAtUtc = Db.Clock.GetUtcNow().UtcDateTime.AddDays(-31);
            await ctx.SaveChangesAsync();
        }

        await Svc.Recovery.RemoveExpiredAsync();

        using var verify = Db.NewContext();
        Assert.True(await verify.SalesPersons.IgnoreQueryFilters().AnyAsync(p => p.Id == Employee));
        Assert.Contains(await Svc.EmployeeAdvances.EmployeesWithBalanceAsync(), p => p.EmployeeId == Employee);
        Assert.Single(await Svc.EmployeeAdvances.HistoryAsync(Employee));
    }

    [Fact]
    public async Task FR_TXN_14_Legacy_Advance_Entries_Are_Included_Under_Employee()
    {
        var legacyAdvance = await Svc.Payments.CreateAsync(new PaymentForm
        {
            AccountId = SystemAccounts.AdvanceSalary,
            SalesPersonId = Seller,
            Amount = 300,
            Mode = PaymentMode.Bank,
        });
        Assert.True(legacyAdvance.Ok, legacyAdvance.Error);

        var paymentRow = Assert.Single(await Svc.Payments.HistoryAsync(DateOnly.MinValue, DateOnly.MaxValue,
            accountId: SystemAccounts.AdvanceSalary));
        Assert.Equal("Employee", paymentRow.PayTo);
        Assert.Equal(30000, await Svc.EmployeeAdvances.EmployeeBalanceAsync(Employee));
        var employeeRow = Assert.Single(await Svc.EmployeeAdvances.EmployeesWithBalanceAsync());
        Assert.Equal((Employee, "Employee", 30000L), (employeeRow.EmployeeId, employeeRow.EmployeeName, employeeRow.BalancePaise));
        Assert.Contains(await Svc.EmployeeAdvances.HistoryAsync(Employee), row => row.Action == "Advance paid");

        var repayment = await Svc.Receipts.CreateAsync(new ReceiptForm
        {
            IsEmployee = true,
            SalesPersonId = Employee,
            Amount = 100,
            Mode = PaymentMode.Bank,
        });
        Assert.True(repayment.Ok, repayment.Error);
        Assert.Equal(20000, await Svc.EmployeeAdvances.EmployeeBalanceAsync(Employee));
    }
}
