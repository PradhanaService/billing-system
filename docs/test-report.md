# Test report: Version 1.0

**Latest result: 476 automated tests, 476 passed.** 58 requirement IDs have named tests; see
`requirement-test-matrix.md`. All tests run with `dotnet test` in about 30 seconds.

## How testing is organised
| Layer | What it checks | Where |
|---|---|---|
| Unit | Money, volume, IST time, invoice maths, amount in words | `tests/Common`, `tests/Billing/InvoiceServiceTests` |
| Service | Every business rule against a real SQLite database (in memory, built from the real migrations, so tables, checks and triggers are the real ones) | `tests/Masters`, `tests/Ledger`, `tests/Billing`, `tests/Accounts`, `tests/Reports`, `tests/Admin` |
| HTTP | The whole app in memory: login, redirects, security headers, permissions per role, PDF endpoints | `tests/Web` |
| Browser | Real Chromium driving the screens (Playwright), run after every module | scripts kept outside the repo; results below |

## Round 1: security review
| Check | Result |
|---|---|
| Pages without a permission check | Only Login, Access denied, Not found, Error (intended) |
| Every role × every menu page over HTTP (60 cases) | Each role gets exactly what the role table allows; admin-only pages answer 404 |
| PDF endpoints for roles without permission | Refused |
| Raw SQL | One constant `PRAGMA` at startup; all queries are parameterised by EF Core |
| HTML typed into names (`<script>`) | Shown as text, never run (no `MarkupString` anywhere) |
| Bad URL parameters on reports | 400 Bad Request, no crash |
| Login: wrong password, unknown user, inactive user | Same generic message; same timing; logged |
| Open redirect after login (`//evil.com`) | Ignored, goes to `/` |
| Logout without antiforgery token | Refused |
| Ledger and activity log tampering (`UPDATE`/`DELETE`) | Refused by database triggers |
| Two saves at the same moment | Second waits for the first (SQLite `BEGIN IMMEDIATE`), proven by test |
| Known-vulnerable packages | None (`dotnet list package --vulnerable --include-transitive`, NuGet audit on every build) |

## Round 2: one full business day, four users (browser)
Admin creates three users, sets the first invoice number to 7232, adds 2 suppliers (one with a
₹5,000 opening balance), a customer and 2 vehicles. Sales staff make a cash invoice and a
10.5 kL credit invoice and take a cash receipt, bill a customer for 2 trips and take a UPI receipt,
pay ₹50 fuel, close the day with ₹5 short, and run reports. (Written for the earlier four roles; since
Nov 2026 all of this is done on the one Sales login, choosing *Created by* on each invoice.)

| Check | Expected | Seen |
|---|---|---|
| First invoice number | INV-7232 | INV-7232 |
| 10.5 kL × ₹12.35 | ₹129.68 | ₹129.68 |
| Operator receipt modes | Cash only | Cash only |
| Operator opens Payment | Refused | Refused |
| Clerk can change rate | No (read-only) | Read-only |
| Day closing balance | 0 + 150 + 100 − 50 = 200 | 200.00 |
| Trial balance | Debits = credits | 5,579.68 = 5,579.68 |
| Customer statement after paying in full | 0.00 | 0.00 |
| Browser errors (all four users) | None | None |

## Round 3: edge cases
Volume with 2 decimals, amounts with 3 decimals or above the limit, the largest allowed invoice
(no overflow), over-long narration, inactive customer, deleted vehicle, closing a day with no
activity, Tamil names, reversed statement dates, double/triple clicks on Save, and a test that posts
every kind of event and then checks every voucher balances and invoice numbers are gapless.

## Bugs found and fixed during the build
| Module | Bug | Fix |
|---|---|---|
| 2 | Unknown URLs showed a blank page | Friendly 404 page via status-code re-execute |
| 2 | Pages were not interactive, so buttons would have done nothing | `InteractiveServer` for all pages |
| 3 | Times read back from SQLite lost their UTC marker (5½-hour shift risk) | Converter marks UTC; unzoned times refused |
| 4 | User and its log row saved separately (could leave a user with no log) | One transaction |
| 7 | Balance lookup could miss unsaved lines from an earlier posting | Poster saves inside the caller's transaction |
| 10 | Refund party type guessed from the ledger's name | Service returns the party type |
| 12 | A failed day close wiped the counted cash typed by the user | Reload only on success |
| 15 | Backups left `-wal`/`-shm` side files | Backup copy switched to single-file mode |
| 15 | `"Automatic": false` could not switch off the daily backup | Proper boolean parse |
| 16 | A very fast second click could, in theory, save twice | Re-entry guard on every save |

## Update: admin-only areas (Nov 2026)
The screens stay in the black-and-white design. The role rule changed at the client's request: only Admin
sees Users & Roles, Activity Log and Backup; every other role does all business work. Tested over HTTP for each
role: every business page opens, `/admin/*` answers 404, and no page they can open links to the admin areas
(`RoleAccessTests`, `RolePermissionsTests`). Service tests that used to expect "not allowed" for a non-admin
business action now check that the action works.

## Update: two logins and "Created by" (Nov 2026)
Roles reduced to Admin and Sales Person, one active login each (`UserServiceTests.Only_One_Active_Login_Per_Role`).
An old database's operator/clerk/accountant logins become Sales Person on upgrade (`RoleMigrationTests`).
Invoices require *Created by*; Admin adds and removes names; removed names stay on old invoices; the Sales login
cannot change the list and gets 404 on the admin pages (`SalesPersonServiceTests`, `RoleAccessTests`).

## Complete test run (06/11/2026, after the clean-up)
| Check | Result |
|---|---|
| Automated tests (xUnit) | 309 of 309 passed |
| Code coverage | 82% of lines overall; business rules (Services) 86-100%, Ledger 100%, Billing 97%, Accounts 91%. Screens 41% (they are checked in the browser run below) |
| Browser run, fresh database, one full day | 66 of 66 checks passed |
| Security headers | CSP, X-Frame-Options DENY, nosniff, no-referrer present |
| Vulnerable packages | none (app and tests) |
| Windows publish (win-x64, self-contained) | builds, WaterBilling.exe produced |
| Database model vs migrations | no pending changes |

Browser run covered: Admin forced password change; Sales login created, a second one refused; "Created by" names
added; first invoice number 7232; 2 suppliers (one with ₹5,000 opening), a customer, 2 vehicles (A1, A2). Sales
login: no admin items in the menu and 404 on all 4 admin addresses; invoice refused without Created by; cash
INV-7232 ₹150 (Ravi), volume INV-7233 10.5 kL x 12.35 = ₹129.68, customer INV-7234 ₹300 (Kumar); cash receipt
RV-1 pays INV-7233 first; UPI refused without reference, RV-2 saved. Dashboard outstanding ₹5,029.68 equals the
Outstanding page. Cancelling INV-7234 blocked while RV-2 pays it; RV-2 cancelled, then INV-7234 cancelled; view
still shows Created by Kumar. Fuel payment PV-1 ₹50. Closing balance 0 + 150 + 100 - 50 = ₹200; counted ₹195,
refused without reason, closed with reason; entry to the closed day refused. All 8 reports show and print PDF;
Trial Balance 5,279.68 = 5,279.68; Meena statement closes at 0.00; invoice PDF prints. Every screen opens for
its role, Backup now succeeds, the activity log records the day, no browser errors.

## Known limits (agreed Version 1.1 or awaiting the client)
- Meter dispensing (FR-MTR, FR-DSP, FR-OVR) not built: awaiting client confirmation (CLAUDE.md §3, question 9).
- Login lockout, two-step login, hash-chained audit, Excel export, ageing report, manual receipt allocation,
  day reopening, vehicle transfer, dated rate history: Version 1.1 (CLAUDE.md §3).
- Data encryption at rest (NFR-SEC-01): use Windows BitLocker on the shop PC (see handover).
