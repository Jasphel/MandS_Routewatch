# RouteWatch — Test and Verification Record

**Pair:** CLAIRE JASPER MANCAWAN | SHEKINAH MYRRH SOLON  
**Date run:** 11/30/2026  
**Machine / OS:** HP Laptop 15s-fq5xxx, Intel Core i5-1235U, Windows 11 Home (version 10.0.26300, build 26300), x64; Visual Studio 2026  
**.NET SDK (`dotnet --version`):** 10.0.401

> Results below were observed by the pair on 11/30/2026. Screenshot evidence for each item is in
> `VERIFICATION(media).md` (images in the `assets` folder). Source repository: https://github.com/Jasphel/MandS_Routewatch

## 1. Automated tests

Command: `dotnet test RouteWatch.sln -c Release` (run from `C:\A_RouteWatch`; restore and build succeeded; the run ended with `RouteWatch.Tests test net10.0 succeeded`)

| Case | Implemented by (`ShipmentTests.cs`) | Checks | Result |
|---|---|---|---|
| TC-01 Valid API response | `TC01_*` (3) | requested branch/URL; every stored field + UTC timestamp; other-branch payload (outer and inner) rejected, data unchanged | ☑ pass ☐ fail |
| TC-02 HTTP failure preservation | `TC02_*` (3 methods; one runs for 4 status codes) | failure reported (`HttpRequestException`, status code); before/after snapshot equal even when failing body is a valid payload; connection failure | ☑ pass ☐ fail |
| TC-03 Invalid JSON recovery | `TC03_*` (3 methods; one runs for 5 bodies) | `invalid.json` → `InvalidDataException`; snapshot unchanged; wrong-shape/partially invalid/duplicate payloads rejected whole | ☑ pass ☐ fail |
| TC-04 Idempotent sync | `TC04_*` (3) | no duplicates after repeat; TRACK-01 updated in place (same Id); TRACK-03 inserted; TRACK-02 kept; empty response deletes nothing; legacy duplicate DB repaired | ☑ pass ☐ fail |
| TC-05 Branch isolation | `TC05_*` (2) | per-branch queries/filters/summaries; shared `TRACK-01` kept separate; refreshing one branch leaves the other unchanged | ☑ pass ☐ fail |
| TC-06 Filter & summary | `TC06_*` (3) | `InTransit` filter shows only matching rows while totals stay complete; `All` restores; five-status collection; pure functions | ☑ pass ☐ fail |
| TC-07 CSV export | `TC07_*` (3) | header/column order; comma, quote, LF and CRLF values round-trip through a CSV parser; only displayed rows; UTC timestamps; real export file | ☑ pass ☐ fail |
| TC-08 Persistence | `TC08_*` (1) | new service + new context on the same file see all fields | ☑ pass ☐ fail |
| Supporting | `Regression_*`, `ViewModelTests` | branch validation, bad address, delay endpoint URL, busy state, failure/timeout messages | ☑ pass ☐ fail |

Total tests reported by `dotnet test`: **47** passed / **0** failed / **0** skipped. (`Test summary: total: 47, failed: 0, succeeded: 47, skipped: 0`; evidence: `04-test-c.png`.)

Failures and how they were resolved: none; all tests passed on the first run.

## 2. Manual acceptance

### MA-01 — Responsive external operations
Setup: `Start-HubLink.cmd` running; Service address `http://127.0.0.1:5080`, branch `BR-001`; app on disposable data.

| Step | Expected | Observed |
|---|---|---|
| Tick **Use delay test (MA-01)**, click **Refresh from service** | Status shows "Refreshing … 10-second delay test…", "Working…" visible, Refresh/Load/Export disabled | Status changed to the delay-test message; "Working…" appeared and the buttons were disabled. |
| During the ~10 s wait: open the status drop-down, resize/move window | Window stays responsive; no second refresh can start | The drop-down and window stayed responsive; Refresh could not be clicked again while busy. |
| After ~10 s | "Delay test succeeded for BR-001: 5 received. Showing saved records." | After about 10 seconds the success message appeared and 5 shipments were shown. |
| Untick the control; refresh normally | Normal endpoint used | Normal refresh succeeded; total stayed at 5 (no duplicates). |
| Stop HubLink; refresh | "Refresh failed: … Saved records are shown but were NOT updated."; previously saved rows still listed, not reported as new | Refresh failed with the "NOT updated" message; the 5 saved shipments remained visible. |
| Restart HubLink; refresh | Success again; no duplicate rows (total stays 5) | Refresh succeeded again; total remained 5. |

Outcome: ☑ verified ☐ not verified. Notes: the 10-second wait is HubLink's server-side delay; the check is that the app did not freeze during it. Evidence: images 06–12 in `VERIFICATION(media).md`.

### MA-02 — Self-contained release
Command: `dotnet publish .\RouteWatch.Desktop\RouteWatch.Desktop.csproj -c Release -r win-x64 --self-contained true -o .\publish\win-x64` (run from `C:\A_RouteWatch` with Visual Studio closed)

| Check | Observed |
|---|---|
| `publish\win-x64` contains `RouteWatch.Desktop.exe`, `appsettings.json`, `e_sqlite3.dll`, `coreclr.dll`/runtime files, Avalonia + `libSkiaSharp`/`libHarfBuzzSharp` | Present in the publish folder. |
| Launches by double-click outside Visual Studio | Launched successfully with Visual Studio closed. |
| Config read from `appsettings.json` (address/branch pre-filled) | Service address `http://127.0.0.1:5080` and branch `BR-001` were pre-filled. |
| **Load saved** shows stored shipments; data persists after close/reopen | Saved shipments were shown after Load saved and after closing and reopening the app. |
| Refresh, status filter, summary counts, **Export CSV** (open in Excel/Notepad: quoting correct) | Refresh, filter and summary counts worked; the exported CSV had the correct columns and quoting (e.g. `"Depot, North"`, `"Dock ""A"""`). |
| Run on a Windows x64 machine **without** a .NET runtime installed | ☐ done ☑ not possible (no separate Windows PC without .NET was available). A **simulated** check was done instead: on the development laptop `dotnet` was removed from PATH for the PowerShell session (`dotnet --version` fails with "not recognized") and the published exe was launched from `publish\win-x64` (image 17). This is not equivalent to a clean machine. |

Outcome: ☑ verified (on the development machine) ☐ not verified. Notes: the self-contained package was launched outside Visual Studio on the development machine only. Evidence: images 15–18 in `VERIFICATION(media).md`.

## 3. Incomplete / known limitations
- The published package was not run on a separate Windows machine without a .NET runtime installed; only the simulated check described in MA-02 was performed.
- Restore reports warning NU1903 for `Tmds.DBus.Protocol` 0.20.0 (transitive dependency of Avalonia, used on Linux only). It does not affect the Windows build and no code change was made for it.
- No other known release-blocking defects.
