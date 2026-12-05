# Progress log

## Session 1: Environment setup & project creation
- Done: .NET 8 solution, Blazor Server app, xUnit test project, folder layout, security headers, 3 startup tests.

## Session 2: Project structure & architecture
- Done: main layout (top bar + side menu), menu as a tested list, friendly 404 page, Content Security Policy, app made interactive, `docs/architecture.md`. 7 tests passing.
- Next: Session 3, database design & EF Core setup.
- Blocked: client answers to Q1 (Trip Cost) and Q2 (meter readings) before Session 3.

## Session 3: Database design & EF Core setup
- Done: EF Core + SQLite, `AppDbContext`, Suppliers table with checks and unique name index, first migration, money/volume/IST helpers, audit columns and edit-conflict check, `docs/data-conventions.md`. 36 tests passing.
- Next: Session 4, Supplier Master (service + screen).
- Blocked: Q1 (Trip Cost) before Session 5 Vehicle Master; Q2 (meter readings) before meter tables.

## Module 4: Login, roles & activity log
(Moved ahead of the masters so every later screen checks permissions and logs actions from the start.)
- Done: cookie login (30 min idle timeout), forced password change at first login, four roles with a permission table, server-side checks in every service, menu filtered by role, Users & Roles screen, append-only activity log (database triggers), sign-out by POST with antiforgery. 79 tests passing.

## Module 5: Supplier & Customer Masters
- Done: SupplierService and CustomerService (search, active/inactive filter, create, edit, delete-if-no-history), opening balance fixed after creation, edit-conflict check, activity log of every change with before/after. Screens for both. 97 tests passing.

## Module 6: Vehicle Master
- Done: Vehicles table and VehicleService. System code proposed (A1, A2 ...) and never reused; Admin may choose a code. Vehicle No. upper case, unique ignoring spaces; nickname default; capacity and rate checks; billable = vehicle Active + supplier Active; rate changes logged separately; supplier cannot be deleted while it has vehicles. 116 tests passing.
- Assumption: Trip Cost stored with no ledger effect; invoices use Rate (client question 1).

## Module 7: Ledger core
- Done: Accounts (seeded), NumberSeries, BusinessDays, Vouchers, append-only LedgerEntries; LedgerPoster (balanced check, open-day check, gapless numbers, running balances, vehicle balances, reversals with original value date); 6 PM business-day calendar; opening balances (P10) posted on party creation; history checks now include ledger lines. Proven that saves cannot interleave. 139 tests passing. See `docs/ledger-design.md`.

## Module 8: Sales Invoice
- Done: Invoices table; InvoiceService (amount by trip or volume with half-up rounding, gapless number shown before save, P1 credit / P2 cash posting through the party, Bill To supplier or customer tagged with vehicle, rate override needs permission + reason and is logged, cancel by reversal keeping the number, previous/next); Sales Invoice and Invoice View screens; invoice PDF (QuestPDF) behind a permission-checked endpoint; amount in words (Indian system). 166 tests passing.

## Module 9: Receipts
- Done: ReceiptAllocations table; ReceiptService (P3 posting, reference required for Bank/UPI, Dispatch cash-only, oldest-first allocation with vehicle-level credit lines and unallocated remainder, balance now/after, allocation preview, cancel with reversal that frees the invoices, history with filters); invoice cancel blocked while receipts pay it; Receipt screen with history. 180 tests passing.
- Note: opening balances are not invoices, so receipts do not allocate against them; any surplus stays "on account" (manual allocation is Version 1.1).

## Module 10: Payments & Ledger Master
- Done: PaymentService (P4 expense with optional vehicle tag, P5 refund to supplier/customer, Bank/UPI reference rule, cash-above-drawer confirmation, cancel by reversal, history); LedgerMasterService (create/edit/deactivate expense ledgers, system ledgers locked, delete only without entries, Admin sets a series' starting number before first use); Payment and Ledger Master screens. 195 tests passing.

## Module 11: Ledger Statements
- Done: StatementService (supplier, customer, vehicle, account/cash book; opening b/f, lines, period totals, closing c/f; by Date or by Value Date); generic ReportTable + ReportPdf + ReportView shared by statements and reports; statement PDF endpoint; Ledger Statement screen. Test proves statement balances equal the stored running balances. 203 tests passing.

## Module 12: Day Sales, Day Closing & Invoice Display
- Done: DaySalesService (cash summary from the Cash ledger: opening + cash sales + cash receipts − cash payments; cancelled items net out; day totals and transaction list; blockers = earlier open days; close day with P8/P9 for differences, reason required, locks the day, carries counted cash to the next day even if it already started); Day Sales screen; Invoice Display for any period with the FR-INV-16 closing balance. Bug found in browser test and fixed: a failed close wiped the counted cash. 214 tests passing.

## Module 13: Dashboard
- Done: DashboardService (month cards, today cards, outstanding from both receivable ledgers, today's opening/closing cash, 6-month sales, last 3 invoices); dashboard screen with month selector, CSS bar chart (no JavaScript; bars link to Invoice Display for the month; hover/focus tooltip; table view), quick access. Live meter tiles (FR-DASH-03/07) are not built: meter dispensing awaits client confirmation. 218 tests passing.

## Module 14: Reports
- Done: ReportService with Daily Sales, Date-wise Sales, Supplier-wise Sales, Vehicle Operational (supplier subtotals, grand total), Supplier-wise Outstanding, Customer Outstanding, Trial Balance, Cash Book; filters by date range, supplier, vehicle; PDF for every report; Reports screen. Tests prove report totals equal ledger totals. Excel export is Version 1.1. Staff Outstanding and Ageing reports are Version 1.1. 227 tests passing.

## Module 15: Backup & Activity Log
- Done: BackupService (SQLite online backup, single self-contained file, integrity check, keeps newest 60, automatic daily backup at startup, logged); Backup screen with restore steps; ActivityLogService (Admin only, filters by date/category/user/text, viewing is logged); Activity Log screen with before/after details. Found and fixed: backups left WAL side files; "Automatic": false could not switch auto-backup off. 235 tests passing.

## Module 16: Testing (three rounds) & bug fixing
- Done: round 1 security review + role-by-page HTTP tests (65); round 2 full business day with four users in the browser; round 3 edge-case tests; re-entry guard on all save buttons; generated requirement-to-test table; `docs/test-report.md`. 311 tests passing.

## Module 17: Installer & deployment
- Done: Windows service hosting; production settings (localhost:5080 only, data in %ProgramData%\WaterBilling); data-protection keys stored with the data (DPAPI on Windows) so logins survive restarts; self-contained win-x64 publish verified; Inno Setup script (service registration with restart-on-failure, locked-down data folder, shortcuts, upgrade and uninstall keeping data); build script that runs tests first; install guide. 311 tests passing.
- Not possible here: compiling the .iss needs Inno Setup on Windows (run `installer\build-installer.ps1`).

## Module 18: Documentation & reviewer preparation
- Done: README (run, test, install, handover index), database diagram, scope & Version 1.1 backlog, demo script (verified end to end in the browser: every figure matches), user guide for the four roles with screenshots, architecture note updated with the service map.
- For the developer: answer the questions in `docs/how-it-works/` in your own words before the review (CLAUDE.md §7, §11).

## Module 21: Back to the black-and-white screens, admin-only rule kept
- Restored every file to commit c4a09dc (Module 18, the black-and-white design), then re-applied only the role
  change from Module 19 (Permission.cs, Program.cs, Routes.razor and the role tests). Removed the arrow glyphs on
  the invoice buttons, the x glyph on the error bar and the em dashes in the docs. The previous state is kept as
  tag `backup-before-restore-c3ed78c`.

## Module 22: Outstanding detail from the Dashboard
- Done: the Dashboard's Outstanding amount box opens a new Outstanding page (OutstandingService: balances per
  supplier and customer from the ledger, unpaid invoices per party). Owed to us / advances / net totals (net equals
  the Dashboard card), filter and search, unpaid invoices with billed/paid/due, a line for opening balance and
  on-account amounts, Statement button that opens the party's statement directly, outstanding PDFs reused.
  No database or business-rule changes. 374 tests passing.

## Fix 23: Dashboard and Outstanding refresh live
- Bug: an open Dashboard or Outstanding page kept old figures after an invoice was saved elsewhere (figures were
  only read when the page opened). Fix: a database interceptor announces every committed save; both screens reload
  at once. Tested: notice comes after commit with the new balance visible, failed saves send none; two-window
  browser check. 377 tests passing.

## Module 24: Two logins and "Created by" on invoices
- Done: roles reduced to Admin and Sales Person, one active login per role (server-checked); existing
  operator/clerk/accountant logins become Sales Person on upgrade. New Sales Persons list (Admin only: add,
  remove; a used name leaves the list but stays on its invoices). Sales Invoice has a required "Created by"
  dropdown, kept between invoices; shown on the invoice, PDF and activity log. 309 tests passing.

## Chore 25: Clean code, comments, complete test
- Done: removed the unused "IsReady" menu flag; every source file (99 of 99) opens with a plain-English
  explanation; new docs/code-guide.md (which file holds which business area). Complete test: 309 tests,
  66-step browser day, headers, packages, Windows publish all pass (docs/test-report.md).

## Fix 26: Free choice of passwords
- Done (client request): passwords may be any letters, numbers or symbols in any mix; only rules left are
  at least 4 characters and not the same as the user name. 313 tests passing; checked in the browser.

## Module 27: "Created by" follows the login
- Done (client request): on the Sales login the Created by dropdown lists only the names the Admin added; on
  the Admin login it is fixed to "Admin" (no sales person stored; view, PDF and log show Admin). "Admin"
  cannot be added as a sales person. 315 tests passing; both logins checked in the browser.

## Module 28: Soft delete and Recovery
- Done (client request): deleting a supplier, customer, vehicle, ledger or sales person name only hides it.
  New Recovery page for both logins (after Backup for Admin, at the bottom for Sales): lists deletions of the
  last 30 days with who and when; both roles can restore. After 30 days a background job removes them for
  good; a removed vehicle's code is kept so it is never reused. Delete, restore and final removal are all in
  the activity log. Upgrade of an existing database checked. 326 tests passing; both logins checked in the browser.

## Module 29: "Deleted by" on every delete
- Done (client request): deleting a supplier, customer, vehicle or ledger asks "Deleted by". Sales login:
  dropdown of the Admin's sales persons (required, server-checked); Admin login: fixed to "Admin". Shown on
  Recovery and in the activity log ("Deleted by Ravi"). 328 tests passing; both logins checked in the browser.

## Module 31: Desktop app window and installer
- Done (client request): new `desktop/WaterBilling.Desktop` (Windows Forms + WebView2): one Water Billing
  window, own icon, single instance, waits for the service, PDFs in their own app window, no browser UI.
  Installer (Inno Setup) now installs it, adds one desktop/Start icon for it, installs the WebView2 Runtime
  when missing and opens the window at the end. Built and checked here; first real install to be done on Windows.

## Chore 32: Client colour theme
- Done: palette Deep Space #1B262C (top bar, text), Royal Blue #0F4C75 (selection, primary buttons, links),
  Sky Focus #3282B8 (focus outlines, hover borders, chart bars), Soft Cloud #BBE1FA (side menu, table headers,
  sign-in background). Messages keep red/green/amber. App icon re-coloured. Styles only; 328 tests passing.

## 2026-12-04: Employee salary advances
- Done: separate Advance Salary ledger, employee advance payments, repayment receipts, dashboard balance and voucher history. 476 tests passed.
- Next: rebuild the signed setup after the existing Inno Setup compiler and publisher signing key are available.
