# Water Supply & Fleet Billing System: project context for any AI assistant

> **Read this first, completely.** It is the single, up-to-date description of the application
> (as of 30/11/2026, branch `feature/37-design-v2`).
> It replaces earlier notes wherever they disagree: older files in `/docs` (architecture.md,
> database.md, user-guide.md, test-report.md, ...) were written before the client's Nov 2026 changes.
> `CLAUDE.md` in the repo root is the original project brief and working rules; the business rules
> below are newer and win where they differ (the client changed them; see section 12).

---

## 0. How to use this document with an AI assistant

Paste this whole file at the start of a new chat, then say what you want, for example:
"Using the project context above, add X to the Receipt screen. Plan first, then show the code."

Rules every assistant must follow on this project (from `CLAUDE.md`, still in force):

1. **Plan first, then build.** Give a short plan (files, steps) and wait for approval before coding.
2. **One module at a time**, small steps, one Git branch per task, clear commit messages.
3. **Beginner-friendly:** the developer is new to .NET and must be able to explain every line to a
   reviewer (a retired Deloitte IT professional). Explain new syntax simply.
4. **Never silently change a business rule.** If code and the rules below disagree, ask.
5. **Layer discipline:** business logic in `src/Services`, screens in `src/Pages`, reusable UI in
   `src/Components`. Screens never talk to the database directly.
6. **Money is exact:** always `long` paise, never `double`/`float`. Round half-up.
7. **The ledger is permanent:** ledger rows are never updated or deleted (database triggers block it).
   Mistakes are corrected with reversal entries.
8. **Tests with every change**, named by requirement ID where one exists (e.g. `FR_INV_01_...`).
9. **Manual changes always leave a record** (who, when, reason) in the Activity Log.

---

## 1. What the application is

A **Windows desktop application** for **Shree Karunambika Traders**, who sell water at a filling point.
Commercial water tankers (vehicles), each owned by a **supplier** (e.g. Sangeetha Water Supply,
Kaveri Tankers), come to fill. **Every fill (trip) becomes a sales invoice** billed to the vehicle's
supplier. Invoices post automatically to a **double-entry ledger**. Suppliers pay later with
**receipts** (Cash, Bank or UPI). The shop pays expenses with **payments**. Reports, backups and
an activity log complete it.

- Runs on **one shop PC** (Windows 10/11, 64-bit). No internet needed to use it.
- Two logins: **Admin** and one shared **Sales** login (several sales people share it and pick their
  name on each invoice / edit / delete).
- Indian formats: `4,94,784.00`, dates `DD/MM/YYYY`, 12-hour time, IST. Business day runs 6 PM to 6 PM.

---

## 2. Technology

| Part | Used |
|---|---|
| Language / runtime | C# on **.NET 8** (`global.json`: SDK 8.0.100+, roll forward) |
| UI | **ASP.NET Core Blazor Server** (interactive server components) |
| Desktop window | `desktop/WaterBilling.Desktop`: WinForms + **Microsoft Edge WebView2** (no browser, no address bar) |
| Database | **SQLite** via **Entity Framework Core 8** (WAL mode), migrations in `src/Data/Migrations` |
| PDF | **QuestPDF** (Community licence) |
| Icons | **Phosphor Icons** 2.1.1 (MIT), generated into `src/Components/PhosphorIcons.cs` by `tools/phosphor_icons.py` |
| Tests | **xUnit**, **bUnit** 1.31.3 (screen tests), `Microsoft.AspNetCore.Mvc.Testing` (HTTP tests), **Playwright** scripts (browser, `tests/E2E`) |
| Installer | **NSIS** script `installer/WaterBilling.nsi` (builds on Linux/Windows) + older **Inno Setup** script `installer/WaterBilling.iss` (Windows) |
| Code signing | `osslsigncode` via `installer/sign.sh` (self-signed certificate for now; see section 11) |
| Source control | Git + GitHub `PradhanaService/billing-system`, branch `feature/37-design-v2` |

The original spec PDFs (`docs/spec/`) recommended React/NestJS/PostgreSQL/AWS: **ignored on purpose**.
The business rules in them still apply except where changed below.

---

## 3. How it runs on the shop PC (architecture)

```
WaterBillingSetup.exe  (installer)
   ├─ C:\Program Files\Water Billing\
   │     WaterBilling.exe      = the app (Blazor Server) running as a Windows SERVICE "WaterBilling",
   │                             starts with Windows, Local Service account, listens ONLY on http://localhost:5080
   │     WaterBillingApp.exe   = the desktop WINDOW (WebView2) the user opens from the desktop icon;
   │                             shows localhost:5080; PDFs open in their own window
   │     appsettings.json / appsettings.Production.json
   ├─ C:\ProgramData\WaterBilling\         (HIDDEN folder; only Administrators, SYSTEM, the service)
   │     waterbilling.db       = the SQLite database (+ -wal / -shm files while running)
   │     Backups\              = daily automatic backups + "Backup now" + safety copies
   │     backup-folder.txt     = the backup folder chosen by the Admin (if changed)
   └─ Desktop + Start menu icon "Water Billing"; Settings > Apps entry with uninstaller
```

- Uninstall removes the program and the service but **keeps** `C:\ProgramData\WaterBilling`.
- Upgrades: install the new setup over the old one; the database is migrated automatically on start.
- Development: `dotnet run --project src` (uses `src/App_Data/waterbilling.db`), open the printed URL.

---

## 4. Repository layout

```
CLAUDE.md                     original brief + working rules
src/                          the app (WaterBilling.csproj)
  Program.cs                  services, pipeline, PDF routes (/pdf/invoice/{id}, /pdf/report, /pdf/trip-report, /pdf/statement)
  Data/AppDbContext.cs        EF model, seed data (system ledgers 1-12, number series), check constraints, triggers
  Data/Entities/              Account, ActivityLog, BusinessDay, Customer, Invoice, LedgerEntry, NumberSeries,
                              ReceiptAllocation, RetiredVehicleCode, SalesPerson, Supplier, User, Vehicle, Voucher, Enums
  Data/Migrations/            14 migrations (latest: ReceiptAllocationFromAdvance)
  Services/Accounts/          Advances, Dashboard, DaySales, LedgerMaster, Outstanding, Payment, Receipt, Statement
  Services/Admin/             ActivityLog, Backup (backup/restore/delete-all), SalesPerson
  Services/Billing/           InvoiceService, InvoiceMath, InvoiceSearch, MeterReadingService, PayState, TripDetails
  Services/Common/            Money (paise), IndianTime, Volume (tenths of kL), AmountInWords, Result, VoucherNumbers ...
  Services/Ledger/            LedgerPoster (posting/reversal), LedgerQueries, BusinessCalendar, OpeningBalances
  Services/Masters/           SupplierService, VehicleService, CustomerService, PartyRules
  Services/Recovery/          RecoveryService (Recycle Bin), RecoveryCleanupJob (removes after 30 days)
  Services/Reports/           ReportService (older 8 reports), TripReportService (the Reports screen)
  Services/Security/          AuthService, UserService, Permission/RolePermissions, CurrentUser, PasswordRules
  Pages/                      Blazor screens (section 6)
  Components/                 Icon, PhosphorIcons, Modal, PageHeader, PageMessage, ReportView, Pdf/*, Layout/* (menu)
  wwwroot/app.css             all styles (colour tokens at the top)
desktop/WaterBilling.Desktop/ the WebView2 window (MainForm.cs, Program.cs)
installer/                    WaterBilling.nsi, WaterBilling.iss, build-installer.sh (Linux), build-installer.ps1 (Windows),
                              sign.sh, trust/Trust Water Billing publisher.cmd
tests/                        xUnit project; folders per area; Ui/ (bUnit), Integration/, Web/ (HTTP), E2E/ (Playwright)
tools/                        phosphor_icons.py, requirement_matrix.py
docs/                         spec PDFs, guides, test reports, this file
.github/workflows/windows-installer.yml   builds + installs + checks the setup on a Windows runner on every push
```

---

## 5. Users, roles and security

- **Two roles, one active login each:** `Admin` and `SalesPerson` (user name `sales`). The server refuses
  a second active login for a role. Users are deactivated, never deleted.
- **Admin** can do everything. **Sales** can do all business work but **not** the Admin pages
  (Password Management, Sales Persons, Activity Log, Backup & Restore). Admin pages answer
  "Page not found" for Sales (no hint they exist). Permissions are checked **in the services** for every
  action (`RequireAsync(Permission.X)`), not just by hiding buttons.
- **Sales Persons list** (Admin page): names the shared Sales login picks for "Created by" (invoices),
  "Deleted by" (deletes) and "Who is editing" (edits). Admin's actions are recorded as "Admin".
- Passwords: PBKDF2 hashes (ASP.NET Core Identity `PasswordHasher`), at least 4 characters, not the user name.
  First install: `admin` / `Admin@123`, forced change at first sign-in.
- Changing a password, role or status changes the user's `SecurityStamp`: open sessions are signed out.
- Cookie login; the service listens on localhost only; the data folder is locked to admins/service.

---

## 6. Screens (menu order) and what each does

| Menu | Route | Who | Purpose |
|---|---|---|---|
| Dashboard | `/` | both | Month & today cards (sales, receipts, payments, cash/credit sales, outstanding), 6-month chart, quick access, recent invoices (last 3) with status |
| Supplier Master | `/suppliers` | both | Suppliers (name unique, phone, opening balance Dr/Cr, active/inactive). Name opens `/suppliers/{id}/vehicles` |
| Vehicle Master | `/vehicles` | both | List first (search, supplier filter, show active/inactive/all); Add vehicle form: code (letter+number, never reused), vehicle no., supplier, capacity (L), rate per trip, status |
| Ledger Master | `/ledgers` | both | Expense ledgers (Vehicle Maintenance, Fuel Expense, Oil Change, Others + user-made); system ledgers locked; starting invoice number |
| Sales Invoice | `/invoices/new` | both | Create a trip invoice; Previous / Next / Search through saved invoices; View, Edit, Edit meter readings |
| Invoice Display | `/invoices` | both | Filter list (text, search-in, supplier, status, dates, time range) with a **View** button, 5 stat cards, status pills, Edit (asks who is editing), View, Print |
| (view) | `/invoices/{id}` | both | Read-only invoice, PDF print |
| (edit) | `/invoices/{id}/edit` | both | Edit capacity, rate, In/Out time, meter End readings |
| Receipt | `/receipts` | both | Money from a supplier against ticked pending invoices; advance; Receipt History pop-up (cancel) |
| Payment | `/payments` | both | Money paid out (expense ledger or refund to a party); Payment History pop-up with Ledger filter + total |
| Reports | `/reports` | both | Vehicle Trip Report (From, To, Supplier, Vehicle) + Export PDF |
| Password Management | `/admin/users` | Admin | Two cards (Admin, Sales Person): set a password (creates the Sales login if missing) |
| Sales Persons | `/admin/sales-persons` | Admin | Add/remove names used by the Sales login |
| Activity Log | `/admin/activity-log` | Admin | Read-only log: Done by (name + login), category, action, record, before/after, reason; filters incl. User |
| Backup & Restore | `/admin/backup` | Admin | Backup now, choose backup folder, restore (list or Browse), Delete all data |
| Recycle Bin | `/recovery` | both | Deleted suppliers/vehicles/ledgers/sales persons; restore within 30 days |
| (other) | `/outstanding` | both | Supplier/customer balances (reached from the Dashboard "View details") |

Removed on the client's request: Customer Master screen, Ledger Statement screen, Bill To customer on
the invoice, Reference No. on receipts/payments (services kept where useful). (Payment Mode was removed in
Nov 2026 and brought back as Cash / Credit on 30/11/2026, see 7.4.)

Design: palette "Chathams Blue & Pampas" (`--accent #10497A`, `--top1 #0B3457`, `--ink #17283A`,
`--tint #F4F3EE` ...), tokens at the top of `src/wwwroot/app.css`. Phosphor icons: Duotone in menu,
page headers, cards and section titles; Regular in buttons.

---

## 7. Business rules (CURRENT, after all client changes)

### 7.1 Money, dates, numbers
- Money stored as `long` **paise**; `Money.FromRupees/ToRupees/Format`. Rounded half-up to paise.
- Meter readings / volumes stored as `long` **tenths of a kL** (28451.2 kL = 284512). One decimal max.
- Times stored in **UTC**, shown in **IST**. Business date: before 18:00 IST = same day; from 18:00 = next day.
  (So an invoice saved at 11 PM on 20/11 carries the date 21/11. This is intended.)
- Gapless number series (`NumberSeries`): invoices `1, 2, 3...` (numbers only); receipts stored `RV-n`,
  payments `PV-n`, reversals `REV-n`, but receipts/payments are **shown as plain numbers** (`VoucherNumbers.Plain`).
  A number is taken inside the save transaction, so a failed save never skips a number.

### 7.2 Ledger (never break these)
- Every event posts balanced lines (total debit = total credit) through `LedgerPoster.PostAsync`.
- Ledger lines are append-only (SQLite triggers `TR_LedgerEntries_NoUpdate/NoDelete`, same for ActivityLogs).
- Corrections = `LedgerPoster.ReverseAsync` (swap Dr/Cr, cite the original), never edits.
- Posting codes: P1 credit sale (Dr Party, Cr Water Sales); P2 cash sale (P1 + Dr Cash in Hand, Cr Party:
  the trip shows on the supplier's statement and nets to zero);
  P3 receipt (Dr Cash/Bank/UPI, Cr Party; split by vehicle for matched invoices, untagged "on account" rest);
  P4 expense payment (Dr Expense, Cr Cash/Bank/UPI); P5 refund to party (Dr Party, Cr Cash/Bank/UPI);
  P8/P9 cash short/over at day close; P10 opening balance; P11 cancellation (reversal).
- Closed business days cannot be posted to.
- System ledgers (seeded ids 1-12): Cash in Hand, Bank, UPI Clearing, Trade Receivables - Suppliers,
  Trade Receivables - Customers, Water Sales, Cash Over/Short, Opening Balance Equity, Vehicle Maintenance (9),
  Fuel Expense (10), Oil Change (11), Others (12).

### 7.3 Suppliers and vehicles
- Supplier name unique (case-insensitive); phone required; opening balance posts once (P10).
- Vehicle code: one letter + number (e.g. A13), proposed by the system, never reused (`RetiredVehicleCodes`).
- Vehicle number uppercase and unique; capacity in litres; **rate per trip** (all billing is per trip).
- Inactive vehicle or inactive supplier cannot be invoiced.
- Delete only when the record has no history; delete = soft delete to the **Recycle Bin** (30 days, then
  removed by `RecoveryCleanupJob`); "Deleted by" required on the Sales login.

### 7.4 Sales invoice (one trip)
- Staff type the **vehicle code**; name, supplier, capacity and rate fill in from Vehicle Master.
- Amount = trips (1) x rate. No GST.
- **Payment Mode: Cash or Credit** (client, 30/11/2026), chosen for **every** invoice (no default: Save stays
  off until one is chosen; it resets after each save).
  - **Cash** = the supplier pays at the counter: the invoice is saved **Paid** at once (P2 posting, money in
    Cash in Hand, counted in the day's cash and Dashboard "Cash Sales"). **No receipt** is needed and it never
    appears in Receipt's pending invoices. Invoice Display shows "Paid · cash at billing".
  - **Credit** = pay later: the invoice is saved **Not paid** (P1) and is paid by a **receipt** later
    (Receipt > pending invoices, 7.7), or straight away by the supplier's advance if it covers the whole trip.
  - The mode cannot be changed on Edit (cancel and create a new invoice instead). Editing a Cash invoice's
    rate keeps it Paid and posts the difference in cash; cancelling it gives the cash back (reversal).
- Bill To is always the vehicle's supplier.
- "Created by": Admin login = Admin; Sales login must pick a name.
- Trip Timing: In and Out date (picked) and time (typed, e.g. `11:05 AM`); **both are required**
  (client, 30/11/2026; also on Edit); Out cannot be before In. Dates default to today's business date.
  Code: `TripDetails.RequiredTimes`.
- **Rate for this trip only** (client, 30/11/2026): "Change rate for this trip" under the Rate box opens a
  "Rate for this trip only" section (rate + required reason). Only this invoice gets that rate; Vehicle Master
  keeps its rate for future trips. Logged as `INVOICE_RATE_OVERRIDDEN`; the invoice's `RateSource` = Overridden.
- Save = invoice + ledger posting in **one database transaction**.
- Payment status shown on a saved invoice: **Not paid / Paid / Cancelled** (Part paid can no longer
  happen for new data, see 7.7).

### 7.5 Meter readings (three meters: Meter 1, 2, 3)
- Each meter's readings form a **chain**: one trip's End reading is the next trip's Start reading.
- **Start is never typed** (locked, grey): it is the End of the previous trip on that meter.
  It is typed only on a meter's **first** trip.
- **Only End readings are typed or corrected.** Correcting an End makes the **next** trip's Start
  follow automatically. A wrong Start is fixed by correcting the previous trip's End.
- **The End box is pre-filled with the last End reading** (client, 30/11/2026), so staff only change the
  last digits of the meters used on the trip.
- An empty End, or an **End equal to its Start**, = the meter was not used on that trip (not saved).
  For a used meter the End must be higher than the Start.
- Clearing an End on a saved invoice takes the meter off that trip; the next trip then starts where
  the previous one ended.
- **Meter replaced or reset:** only the **Admin** can type a new Start (tick "Meter replaced or reset"
  + reason); recorded as `INVOICE_METER_REPLACED`.
- A correction that would make another trip's End lower than its Start is refused.
- Trip order = invoice number, where a corrected copy (Edit) takes the place of the invoice it replaced;
  cancelled invoices are not in the chain.
- Corrections need who is editing + a reason; every changed invoice is logged
  (`INVOICE_METERS_CHANGED`, `INVOICE_METERS_ADJUSTED`). Readings never change money (no ledger entry).
- Where: Sales Invoice (new invoice; "Edit meter readings" on a saved one) and Invoice Display > Edit.
- Code: `Services/Billing/MeterReadingService.cs` (`MeterChain`, `ApplyAsync`, `UpdateAsync`),
  `InvoiceService.ChainedMetersAsync` (new invoices), `InvoiceService.EditAsync` (edit page).

### 7.6 Editing and cancelling invoices
- **Edit (Invoice Display > Edit):** capacity, rate, In/Out time (required), meter End readings.
  **Always saved on the SAME invoice, same number** (client, 30/11/2026).
  - Money changes (rate/capacity/times): the old ledger posting is **reversed** (REV-n) and the corrected
    one is **posted as a journal entry** (JV-n, so no invoice number is used up), both with the invoice's
    own date as value date (`LedgerPoster.PostAsync(valueDate:)`). The invoice's `VoucherId` points to the JV.
    Receipts stay with the invoice; the new amount cannot be below money already received; a higher
    amount is paid from the advance only if the advance covers all of it.
  - Meter End changes: on the same invoice, the next trip follows (7.5).
  - Sales login must say which sales person is editing. Logged `INVOICE_EDITED` with before/after values.
  - Older data may still contain "corrected copies" from the earlier rule (`ReplacesInvoiceId` /
    `ReplacedByInvoiceId`); they keep displaying correctly and the meter chain handles them.
- **Cancel:** needs a reason, reverses the posting, keeps the number, status Cancelled.
  If a receipt was ticked for the invoice, that receipt must be cancelled first; money that came from an
  **advance** simply goes back to the advance.

### 7.7 Receipts and advances (client scenario, Nov 2026)
- Choose supplier, mode (Cash/Bank/UPI), tick **pending invoices** (multi-select drop-down with search,
  select all, chips, selected table). The amount fills in with their total and can be changed.
- **No part payments:** the amount must be **at least** the total of the ticked invoices; less is refused
  (screen and service). Ticked invoices are paid in full.
- **More than the total = advance:** the extra stays on the supplier's account (ledger: whole amount
  credited at once, so the supplier's balance shows Cr). Screen shows
  "₹X pays the N selected invoices · ₹Y kept as advance" and "Advance with us: ₹Y".
- **Advance use:** each new invoice for that supplier is paid from the advance automatically
  (oldest receipt first) **only if the advance covers the whole invoice**; otherwise the invoice stays
  Not paid and the advance waits. Matches made this way are `ReceiptAllocation.FromAdvance = true`
  ("Paid · Receipt N (from advance)" on Invoice Display).
- Advance available = active receipts' unmatched money − refunds paid back to the party (Payment > refund).
- Supplier with nothing pending: the whole amount is an advance. (In the service, a receipt with nothing
  ticked pays **whole** open invoices oldest first and keeps the rest as an advance; never part paid.)
- The Vehicle Trip Report's outstanding adds up unpaid invoices; the ledger balance also nets off any waiting
  advance (report outstanding − advance = ledger balance).
- No Reference No. box. Receipt numbers shown as plain numbers.
- Receipt History pop-up: invoices paid, "Advance not yet used: ₹X", cancel with reason
  (reverses and un-matches everything it paid).
- Code: `Services/Accounts/ReceiptService.cs`, `Services/Accounts/Advances.cs`.

### 7.8 Payments
- Ledger (expense or refund to a party), pay to, vehicle (optional), mode, amount, narration. No Reference No.
- Paying more cash than is in hand needs a confirmation tick.
- Payment History pop-up: filters From/To, Mode, **Ledger**, Status, and **Total paid** (posted only).
- Cancel = reversal with reason.

### 7.9 Day close (Day Sales service; screen removed from the menu in the final design)
- Closing balance = opening + cash sales + cash receipts − cash payments; a difference needs a reason
  and posts P8/P9; closing locks the date. (`DaySalesService`; still tested.)

### 7.10 Reports
- **Vehicle Trip Report** (`TripReportService`): From, To, Supplier (All/one), Vehicle (All/one, follows the
  supplier). Shapes: all suppliers (vehicle summary per supplier + subtotals + grand total); one supplier
  (trips grouped by vehicle + subtotals); one vehicle (its trips). Columns include invoice, date, vehicle no.,
  In/Out time, trips, trip cost, status; totals: trips, bill, received, outstanding. Cancelled invoices
  excluded. Export PDF has the same rows. Report total = Water Sales ledger for the same filter.
- Older reports (Daily Sales, Date-wise, Supplier-wise, Vehicle Operational, Supplier/Customer Outstanding,
  Trial Balance, Cash Book) still exist in `ReportService` and `/pdf/report` but are not on the screen.

### 7.11 Admin
- **Password Management:** set Admin or Sales password (with confirm); "works from the next sign-in".
- **Activity Log:** append-only; `DoneBy` = sales person name or Admin; filter by User (Admin + names).
  Every view of the log is itself logged.
- **Backup & Restore:**
  - Backup now (SQLite online backup, integrity-checked, single file `waterbilling-YYYYMMDD-HHMMSS[-auto|-before-restore|-before-delete-all].db`);
    one automatic backup per day at start-up; newest 60 kept.
  - Backup folder typed by the Admin (write-checked), saved in `backup-folder.txt`.
  - Restore from the list or Browse (upload): file checked (SQLite + our tables), **safety copy first**,
    type `RESTORE`, everyone signed out, older backups migrated.
  - **Delete all data:** Admin password + type `DELETE ALL DATA`, safety backup first; keeps the two logins,
    system ledgers and backups; numbering restarts at 1; ledger triggers restored.
- **Recycle Bin:** restore within 30 days.

---

## 8. Data model (main tables)

| Table | Key columns / notes |
|---|---|
| Suppliers / Customers | Name, NormalizedName (unique), Phone, Status, soft-delete fields (DeletedAtUtc, DeletedBy...) |
| Vehicles | Code, VehicleNo (unique), SupplierId, TankCapacityLitres, RatePaise, Status, soft delete |
| Invoices | InvoiceNo, DisplayNo, InvoiceDate, VehicleId, SupplierId, BillToType, PaymentMode, Trips, RatePaise, AmountPaise, AllocatedPaise, Status (Posted/PartPaid/Paid/Cancelled), VoucherId, ReversalVoucherId, SalesPersonId, CapacityLitres, InTimeUtc, OutTimeUtc, Meter1..3 Start/EndTenths, VolumeTenths, ReplacesInvoiceId, ReplacedByInvoiceId, Version |
| Vouchers | Type (Sales/Receipt/Payment/Journal/Reversal), Number, DisplayNo, dates, party, Mode, AmountPaise, Status, ReversesVoucherId, Version |
| LedgerEntries | PostingSeq, VoucherId, LineNo, AccountId, Supplier/Customer/VehicleId tags, EntryDate, ValueDate, Debit/CreditPaise, RunningBalancePaise (append-only) |
| ReceiptAllocations | VoucherId (receipt), InvoiceId, VehicleId, AmountPaise, IsActive, **FromAdvance** |
| Accounts | ledgers (system 1-12 + user expense ledgers) |
| NumberSeries | INVOICE, RECEIPT (RV-), PAYMENT (PV-), JOURNAL, REVERSAL (REV-) |
| BusinessDays | day close records |
| Users | UserName, Role (Admin/SalesPerson), PasswordHash, MustChangePassword, SecurityStamp, Status, LastLoginAtUtc, PasswordChangedAtUtc |
| SalesPersons | Name (soft delete) |
| ActivityLogs | EventAtUtc, UserName, Role, **DoneBy**, Category, Action, EntityType/Id, Before/AfterJson, Reason (append-only) |
| RetiredVehicleCodes | codes that can never be reused |

Enums are stored as text (e.g. `Role = 'Admin'`, `Status = 'Active'`).

---

## 9. Testing

- `dotnet test tests` runs **470 automated tests** (all passing on 30/11/2026): unit tests for services
  (named by requirement ID where one exists), bUnit screen tests (`tests/Ui`), HTTP tests against the
  whole app (`tests/Web`, `tests/Integration/HttpIntegrationTests.cs`), integration tests of a full
  business day (`tests/Integration/FullDayIntegrationTests.cs`, INT_01-05).
- Browser checks (Playwright, run by hand against a fresh app on `http://localhost:5300`, in this order):
  `tests/E2E/full-day.e2e.js` (18 steps), `meter-edit.e2e.js` (8), `advance-payments.e2e.js` (7),
  `transaction-changes.e2e.js` (7). All 40 steps passed on 30/11/2026. Scripts choose Credit unless a step tests Cash.
- Test invoices must carry In/Out times (required); tests use 05/11/2026 09:00 AM to 11:59 PM by default.
  Usage: `node tests/E2E/full-day.e2e.js results.json shots-folder`.
- Test helpers: `tests/Data/TestDatabase.cs` (in-memory SQLite with the real migrations; clock fixed at
  05/11/2026 10:00 UTC), `TestServices`, `tests/Billing/BillingFixture.cs`, `tests/Ui/UiTest.cs`,
  `tests/TestAppFactory.cs`.
- Test reports: `docs/master-test-report.md` (final master test and code review, 30/11/2026),
  `docs/test-report-design-v2.html` (Design v2 build), `docs/test-report.md` (older rounds).
- Not yet done: install on a real Windows PC / second computer by the developer each release.

---

## 10. Build, install, release

```bash
# Linux/WSL (NSIS):            sudo apt install nsis osslsigncode
bash installer/build-installer.sh        # tests -> publish service + window (win-x64, self-contained) -> sign -> makensis
# Windows (Inno Setup 6):      powershell -ExecutionPolicy Bypass -File installer\build-installer.ps1
# Output: installer/output/WaterBillingSetup.exe  (~87 MB)
```
- Signing: set `SIGN_PFX` (path to .pfx), `SIGN_PFX_PASSWORD`, optional `SIGN_TIMESTAMP_URL`;
  without them the setup is unsigned. Never commit the .pfx or its password.
- GitHub Actions `windows-installer.yml` builds and smoke-tests the setup on Windows on every push and
  keeps `WaterBillingSetup.exe` as an artifact (Actions tab).
- Delivery package (zip): `WaterBillingSetup.exe`, `WaterBilling-Publisher.cer`,
  `Trust Water Billing publisher.cmd`, `READ ME FIRST.txt`.

---

## 11. Code signing and the Windows warning

- The setup is signed with a **self-signed** certificate "Shree Karunambika Traders" (5 years). On the shop
  PC run `Trust Water Billing publisher.cmd` as administrator once, so the prompt shows
  "Verified publisher". **The private key (.pfx) of that certificate was NOT saved to the repository and
  may be lost**; if so, create a new one (see `docs/code-signing.md`) and re-run the trust step on the PC.
- "Windows protected your PC" (SmartScreen) appears for downloaded files without reputation:
  right-click the zip > Properties > **Unblock** before extracting, or copy by USB. Permanent fix: a bought
  OV code-signing certificate or Microsoft Trusted Signing (business must apply).

---

## 12. Decisions and changes from the original spec (keep this list for the handover)

1. Stack: .NET 8 Blazor Server + SQLite + desktop WebView2 window + installer (not React/Postgres/AWS).
2. Two roles only (Admin, shared Sales login) with a Sales Persons name list.
3. Billing per trip only (no volume billing); invoice numbers are plain numbers.
4. Customer Master, Ledger Statement, Bill To customer, Day Sales menu item removed from screens.
5. Payment mode on the invoice: removed in Nov 2026 (all invoices Not paid), **brought back on 30/11/2026 as
   Cash (paid at once, no receipt) / Credit (paid later by receipt)**, chosen for every invoice, no default.
6. Reference No. removed from receipts and payments; voucher numbers shown without RV-/PV-.
7. Invoice edit is saved on the same invoice and number (30/11/2026; before that: cancel + corrected copy).
   The ledger is still corrected by reversal + new posting (JV), never edited.
8. Receipts: invoices ticked by hand (spec said automatic oldest-first in V1.0).
9. **Advance payments**: extra money kept on account and used automatically, only for whole trips.
10. **No part payments** on receipts.
11. **Meter Start locked** (previous End); only End editable; Admin-only reset for a replaced meter;
    corrections flow to the next trip. (Spec had locked readings as Version 1.1.)
12. Reports screen = Vehicle Trip Report only.
13. Password Management replaces Users & Roles (Admin sets passwords directly).
14. Backup folder chosen by the Admin; Restore and Delete all data added (Admin only, safety copy first).
15. Phosphor Icons; Chathams Blue & Pampas palette.
16. In/Out Time required; End meter box pre-filled with the last End (End = Start means not used);
    rate can be changed for one trip only (reason required); Invoice Display "Search" button renamed "View".
All of these were requested or approved by the client/developer; the client should confirm them in writing.

---

## 13. Open items and ideas (not built)

- **Waiting advance smaller than a trip** (e.g. ₹100 advance, ₹150 trips) is never used automatically.
  Proposed: on the Receipt screen, count the waiting advance first when invoices are ticked, so the
  supplier pays only the difference (₹50). Awaiting the client's decision.
- "Reset Admin password" shortcut (Start menu, Windows-admin only) was started and **removed** on request;
  today a forgotten password is fixed by editing the database (section 14).
- Day close screen is not in the menu (service exists and is tested); decide if the client needs it.
- Install test on the client PC for every release; second-computer test.
- Bought code-signing certificate for a warning-free install.
- Version 1.1 backlog from `CLAUDE.md` (two-step login, lockout, dated rate history, Excel export, ageing report, cloud, ...).

---

## 14. Support recipes

**Forgotten Admin password (keeps all data):**
1. Administrator Command Prompt: `sc stop WaterBilling`
2. `mkdir C:\wbfix` and `copy /y "C:\ProgramData\WaterBilling\waterbilling.db" C:\wbfix\` (keep another copy as backup)
3. Open `C:\wbfix\waterbilling.db` in **DB Browser for SQLite** (Run as administrator; type the path in the
   File name box) > Execute SQL:
   ```sql
   UPDATE Users
   SET PasswordHash = 'AQAAAAIAAYagAAAAEE/vTuAJj+Lk/X4BIcFNLz7dYM5acc4ojrn4P/TfM2nwZLtw1GVnywoVGGo2FdUo5A==',
       MustChangePassword = 1, SecurityStamp = lower(hex(randomblob(16))), Status = 'Active'
   WHERE Role = 'Admin';
   ```
   F5 (expect 1 row), Ctrl+S, close DB Browser.
4. `copy /y C:\wbfix\waterbilling.db "C:\ProgramData\WaterBilling\waterbilling.db"` then `sc start WaterBilling`
5. Sign in `admin` / `Admin@123`, choose a new password, then set the Sales password in Password Management.
   (The hash is ASP.NET Identity v3: PBKDF2-HMACSHA512, 100,000 iterations, 16-byte salt; it works on any PC.)
   If sign-in still fails: `SELECT Id, UserName, Role, Status, substr(PasswordHash,1,20) FROM Users;` and
   `SELECT EventAtUtc, UserName, Action, Reason FROM ActivityLogs ORDER BY Id DESC LIMIT 10;` show why.

**Database location:** `C:\ProgramData\WaterBilling\waterbilling.db` (ProgramData is hidden; type the path).
**Service:** `sc query|stop|start WaterBilling`. **Port:** 5080 (localhost only).

---

## 15. History of client requests (most recent last)

Design v2 (finalized UI/UX, Chathams Blue palette) built module by module: theme/menu, dashboard,
supplier vehicles page, vehicle master, sales invoice (times, meters, prev/next), invoice display + edit,
receipt pending-invoice multi-select, payment (no reference), vehicle trip report, admin screens
(password management, activity log done-by, backup & restore, delete all data, recycle bin).
Then: desktop app + installer (.exe), code signing and SmartScreen guidance; Sales Invoice without payment
mode (Not paid until receipt); meter Start carried from previous End; meter readings editable with
neighbours following; Phosphor icons; forgotten-password recovery (database edit); then the four client
changes of 28/11/2026 (meters editable in Edit, Start not editable, payment history ledger filter,
advance payments), followed by "no part payments" and "advance only for whole trips".
30/11/2026 transaction-module round: In/Out time required, Invoice Display "View" button, edit saved on the
same invoice, rate for one trip only, End meter reading pre-filled. Then Cash / Credit on the invoice
(Cash = paid at once, no receipt; Credit = receipt later).
