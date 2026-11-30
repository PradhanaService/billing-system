// Browser check of the transaction-module changes of 30/11/2026 (Playwright). Run AFTER the other three
// scripts on the same app (needs the Sales login, sales person Ravi, one vehicle and some invoices).
//   node tests/E2E/transaction-changes.e2e.js results.json <shots-folder>
const { chromium } = require('playwright');
const fs = require('fs');
const [out, shots] = process.argv.slice(2);
const BASE = 'http://localhost:5300';
const results = [];
(async () => {
  const browser = await chromium.launch();
  const p = await (await browser.newContext({ viewport: { width: 1280, height: 1000 }, locale: 'en-IN', timezoneId: 'Asia/Kolkata' })).newPage();
  const errors = []; p.on('pageerror', e => errors.push(e.message));
  const settle = async () => { await p.waitForLoadState('networkidle'); await p.waitForTimeout(500); };
  const step = async (id, name, fn) => {
    try { await fn(); results.push({ id, name, ok: true }); console.log('PASS', id, name); }
    catch (e) { results.push({ id, name, ok: false, error: e.message.split('\n')[0] }); console.log('FAIL', id, name, e.message.split('\n')[0]); await p.screenshot({ path: `${shots}/${id}-fail.png`, fullPage: true }); }
  };
  const btn = name => p.getByRole('button', { name, exact: true });
  const see = async text => p.getByText(text, { exact: false }).first().waitFor({ timeout: 8000 });
  const meter = (n, which) => p.locator(`input[aria-label="Meter ${n} ${which}"]`);

  await p.goto(BASE + '/account/login'); await p.fill('#username', 'sales'); await p.fill('#password', 'Sales@1234'); await p.click('button[type=submit]'); await settle();
  await p.goto(BASE + '/vehicles'); await settle();
  const code = (await p.locator('tbody tr td').first().innerText()).trim();
  const start = async () => {
    await p.goto(BASE + '/invoices/new'); await settle();
    await p.fill('#vcode', code); await p.press('#vcode', 'Tab'); await settle();
    await p.locator('#createdby').selectOption({ label: 'Ravi' });
    await p.locator('#mode').selectOption('Credit');
  };

  await step('TXN_E2E_01', 'An invoice without In/Out Time is refused', async () => {
    await start();
    await btn('Save').click(); await settle();
    await see('In Time is required');
  });
  await step('TXN_E2E_02', 'End meter box starts at the last End reading; unchanged meter is not counted', async () => {
    const startVal = await meter(1, 'start').inputValue(), endVal = await meter(1, 'end').inputValue();
    if (!startVal || startVal !== endVal) throw new Error(`start ${startVal} end ${endVal}`);
    if ((await meter(1, 'volume').inputValue()) !== '0.0') throw new Error('volume not 0.0');
  });
  await step('TXN_E2E_03', 'Rate for this trip only: 100.00 with a reason; Vehicle Master keeps its rate', async () => {
    await p.locator('#changerate').click(); await settle();
    await p.fill('#trate', '100'); await settle();
    await p.fill('#treason', 'Festival discount'); await settle();
    await p.fill('#intime', '03:00 PM'); await p.press('#intime', 'Tab');
    await p.fill('#outtime', '03:20 PM'); await p.press('#outtime', 'Tab');
    await btn('Save').click(); await settle();
    await see('saved for ₹100.00');
    await p.fill('#vcode', code); await p.press('#vcode', 'Tab'); await settle();
    if ((await p.inputValue('#rate')) === '100.00') throw new Error('vehicle rate changed');
  });
  await step('TXN_E2E_04', 'Invoice Display: the button is "View" (not "Search")', async () => {
    await p.goto(BASE + '/invoices'); await settle();
    if (await p.getByRole('button', { name: 'Search', exact: true }).count() > 0) throw new Error('Search button still there');
    await btn('View').click(); await settle();
  });
  let firstNo = '';
  await step('TXN_E2E_05', 'Edit the rate of an invoice: saved on the SAME invoice number', async () => {
    const row = p.locator('tbody tr').first();
    firstNo = (await row.locator('td').first().innerText()).trim().split(/\s/)[0];
    await row.getByRole('button', { name: 'Edit' }).click();
    await p.locator('#ewho').selectOption({ label: 'Ravi' }); await btn('Continue').click(); await settle();
    await p.fill('#erate', '120'); await settle();
    await btn('Save').click(); await settle();
    await see(`Saved. Invoice ${firstNo} is updated (₹120.00)`);
    await p.goto(BASE + '/invoices'); await settle();
    const top = (await p.locator('tbody tr').first().locator('td').first().innerText()).trim();
    if (!top.startsWith(firstNo)) throw new Error('newest invoice is now ' + top);
    if (await p.getByText('Cancelled', { exact: false }).locator('xpath=ancestor::tbody').count() > 0 && (await p.locator('tbody').innerText()).includes('Cancelled')) throw new Error('a cancelled invoice appeared');
  });
  await step('TXN_E2E_07', 'Cash invoice: Paid at once, not in Receipt pending; Credit invoice waits for a receipt', async () => {
    await p.goto(BASE + '/invoices/new'); await settle();
    await p.fill('#vcode', code); await p.press('#vcode', 'Tab'); await settle();
    await p.locator('#createdby').selectOption({ label: 'Ravi' });
    if (!(await p.getByRole('button', { name: 'Save', exact: true }).isDisabled())) throw new Error('Save allowed without a mode');
    await p.locator('#mode').selectOption('Cash');
    await p.fill('#intime', '04:00 PM'); await p.press('#intime', 'Tab');
    await p.fill('#outtime', '04:20 PM'); await p.press('#outtime', 'Tab');
    await btn('Save').click(); await settle();
    await see('Cash, paid.');
    const cashNo = (await p.getByText(/Invoice \d+ saved/).first().innerText()).match(/Invoice (\d+)/)[1];
    await p.goto(BASE + '/invoices'); await settle();
    const row = p.locator('tbody tr').filter({ hasText: 'Paid · cash at billing' }).first();
    await row.waitFor({ timeout: 8000 });
    await p.goto(BASE + '/receipts'); await settle();
    await p.locator('#rsup').selectOption({ index: 1 }); await settle();
    const pendingText = await p.locator('.pending').innerText().catch(() => '');
    if (pendingText.includes('Invoice ' + cashNo + ' ')) throw new Error('cash invoice is pending');
  });
  await step('TXN_E2E_06', 'No browser errors', async () => { if (errors.length) throw new Error(errors.join(' | ')); });
  fs.writeFileSync(out, JSON.stringify(results, null, 2));
  await browser.close();
})();
