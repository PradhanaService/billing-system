using Bunit;
using WaterBilling.Data.Entities;
using WaterBilling.Pages.Accounts;
using WaterBilling.Services.Accounts;

namespace WaterBilling.Tests.Ui;

public class EmployeeAdvanceUiTests : UiTest
{
    public EmployeeAdvanceUiTests() : base(UserRole.SalesPerson) { }

    [Fact]
    public async Task FR_TXN_14_Employee_Advance_Page_Shows_Payment_And_Repayment_Stages()
    {
        var employee = (await S.EmployeeAdvances.ActiveEmployeesAsync()).Single().Id;
        var payment = await S.Payments.CreateAsync(new PaymentForm
        {
            AccountId = SystemAccounts.AdvanceSalary,
            SalesPersonId = employee,
            Amount = 500,
            Mode = PaymentMode.Bank,
        });
        Assert.True(payment.Ok, payment.Error);

        var receipt = await S.Receipts.CreateAsync(new ReceiptForm
        {
            IsEmployee = true,
            SalesPersonId = employee,
            Amount = 250,
            Mode = PaymentMode.Bank,
        });
        Assert.True(receipt.Ok, receipt.Error);

        var page = RenderComponent<EmployeeAdvances>();
        page.WaitForAssertion(() => Assert.Contains("250.00", page.Markup));
        page.FindAll("button").Single(b => b.TextContent.Trim() == "View logs").Click();

        page.WaitForAssertion(() => Assert.Contains("Repayment received", page.Markup));
        Assert.Contains("Advance paid", page.Markup);
        Assert.Contains("Balance after (₹)", page.Markup);
    }
}
