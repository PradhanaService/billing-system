# Master test and code review: 30/11/2026

Branch `feature/37-design-v2`. Everything below was run on the final code after the code review.

## Result

| Check | Result |
|---|---|
| Automated tests (`dotnet test tests`) | **470 passed, 0 failed** |
| Compiler warnings (Release build of the app) | **0** |
| Browser run: full day (`tests/E2E/full-day.e2e.js`) | **18 / 18 steps passed** |
| Browser run: meter readings (`meter-edit.e2e.js`) | **8 / 8 passed** |
| Browser run: advances and payment filter (`advance-payments.e2e.js`) | **7 / 7 passed** |
| Browser run: transaction changes incl. Cash / Credit (`transaction-changes.e2e.js`) | **7 / 7 passed** |
| Installer `WaterBillingSetup.exe` | built and signed; signature verified |

Browser runs: a fresh install (empty database), run in order, in Chromium.
Not covered: running the installer on a real Windows PC (do this once on the shop PC).

## Automated tests by area

| Area | Tests |
|---|---|
| Accounts | 71 |
| Admin | 26 |
| Billing | 65 |
| Common | 21 |
| Data | 12 |
| Design | 19 |
| Integration | 9 |
| Ledger | 23 |
| Masters | 39 |
| Recovery | 10 |
| Reports | 16 |
| Round3 | 8 |
| Security | 49 |
| Ui | 53 |
| Web | 49 |

## Code review findings and what was done

1. **Bug (fixed): a receipt with nothing ticked could still leave an invoice Part paid.** The Receipt screen
   never does this, but the service allowed it, against the client's "no part payments" rule. Now a receipt
   with nothing ticked pays **whole** invoices only, oldest first; anything that cannot pay the next whole
   invoice is kept as an advance. Tests updated (FR_TXN_09, FR_TXN_10, report tests, INT_03).
2. **Warning (fixed): "Delete all data" built SQL from table names** (EF1002). The names come from the
   database's own schema, never from a user, but they are now quoted safely and commented. Build: 0 warnings.
3. **Dead code (removed):** `ReceiptService.PreviewAllocationAsync` and `AllocationsOfAsync` (no screen used them).
4. **Out-of-date comments (fixed):** comments that still described old rules (invoice edit by "corrected copy",
   "no payment choice", "meters optional", "Users & Roles", "Recovery" for the Recycle Bin) now describe the
   current rules. A misplaced comment and an over-long comment line in `InvoiceService` were tidied.
5. **Comments for the client:** every source file starts with a plain-English description; a one-line comment
   was added above 53 main service methods (create, update, cancel, search, list ...) that had none.
6. **Checked and correct (no change):** money is `long` paise everywhere; every save that posts to the ledger
   is one transaction; ledger rows are only added (reversals, never edits); permissions are checked in the
   services; Cash invoices are Paid at once and never pending; Credit invoices wait for a receipt; edits keep
   the invoice number and post a reversal plus a corrected journal entry; meter chain rules hold.

## Note for the client

- The Vehicle Trip Report's "Total outstanding" adds up unpaid invoices. A supplier's ledger balance also
  subtracts any advance they have paid that is still waiting. The two differ only by that waiting advance
  (report outstanding − advance = ledger balance); a test checks this.
