# RouteWatch — Verification Evidence

**Pair:** CLAIRE JASPER MANCAWAN | SHEKINAH MYRRH SOLON  
**Supports:** `VERIFICATION.md`  
**Folder for images:** `evidence/` (same folder as this file). Name each screenshot as shown, and take it
so the **clock/date in the taskbar is visible** where possible.

> Keep captions to one or two sentences: what the picture proves.

---

## 1. Environment
**Screenshot `01-system-info.png`** — System Information (Win+R → `msinfo32`): OS, version, system type.

![System information](assets/01-system-info.png)

Caption: _Windows 11 Home, x64 (fill in)._

**Screenshot `02-dotnet-version.png`** — PowerShell showing `dotnet --version`.

![dotnet version](assets/02-dotnet-version.png)

Caption: _.NET SDK 10.0.401._

---

## 2. Automated tests (TC-01 – TC-08)
**Screenshot `03-build.png`** — `dotnet build -c Release` result (no errors).

![Build](assets/03-build.png)

**Screenshot `04-test-summary.png`** — `dotnet test -c Release --no-build --logger "console;verbosity=normal"`
ending with the Passed/Failed/Skipped totals.

![Test summary](assets/04-test-summary.png)
![Test summary cont.](assets/04-test-summary2.png)
![Test summary cont.](assets/04-test-summary3.png)

**Screenshot `05-test-explorer.png`** _(optional but strong)_ — Visual Studio Test Explorer with all tests green,
TC01–TC08 groups expanded.

![Test Explorer](assets/05-test-explorer.png)

Caption: _Total ___ passed, 0 failed, 0 skipped._

---

## 3. MA-01 — Responsive external operations
Setup screenshot `06-hublink-running.png` — HubLink window open, and the browser showing
`http://127.0.0.1:5080/api/shipments?branchCode=BR-001` with 5 shipments.

![HubLink running](assets/06-hublink-running.png)
![HubLink running cont.](assets/06-hublink-running2.png)

| Step | Screenshot | What it must show |
|---|---|---|
| Delay test started | `07-delay-started.png` | Checkbox ticked, status "Refreshing … 10-second delay test…", "Working…" visible, buttons disabled |
| Interacting while waiting | `08-delay-responsive.png` | Status dropdown open (or window moved) during the wait |
| Delay finished | `09-delay-success.png` | "Delay test succeeded for BR-001: 5 received…", 5 rows, summary 5/1/2/1/1 |
| Repeat refresh, no duplicates | `10-no-duplicates.png` | Total saved still 5 after a second refresh |
| Service stopped | `11-service-offline.jpg` | "Refresh failed … NOT updated", saved rows still listed |
| Service restarted | `12-service-restored.png` | Refresh succeeds again, total 5 |

![Delay started](assets/07-delay-started.png)
![Responsive during delay](assets/08-delay-responsive.png)
![Delay success](assets/09-delay-success.png)
![No duplicates](assets/10-no-duplicates.png)
![Service offline](assets/11-service-offline.jpg)
![Service restored](assets/12-service-restored.png)

Notes: _The delay is HubLink waiting 10 seconds; the app stayed usable throughout (write what you saw)._

---

## 4. Feature checks in the app (supports the repaired defects)
| Check | Screenshot | What it must show |
|---|---|---|
| Filter keeps full summary | `13-filter-intransit.png` | Filter = InTransit shows 2 rows, but summary still 5 / 1 / 2 / 1 / 1 |
| CSV export | `14-csv-export.png` | Exported file opened in Notepad: header, `"Depot, North"` and `"Dock ""A"""` quoted correctly |

![Filter](assets/13-filter-intransit.png)
![CSV](assets/14-csv-export.png)

---

## 5. MA-02 — Self-contained release
**Screenshot `15-publish-command.png`** — `dotnet publish …` finishing without errors.

![Publish](assets/15-publish-command.png)

**Screenshot `16-publish-folder.png`** — `publish\win-x64` in File Explorer showing `RouteWatch.Desktop.exe`,
`appsettings.json`, `e_sqlite3.dll`, `coreclr.dll`.

![Publish folder](assets/16-publish-folder.png)
![Publish folder cont.](assets/16-publish-folder2.png)
![Publish folder cont.](assets/16-publish-folder3.png)

**Screenshot `17-published-app-running.jpg`** — the app launched from the publish folder (Visual Studio closed;
the window title/taskbar should show only the app) with saved records loaded.

![Published app](assets/17-published-app-running.jpg)

**Screenshot `18-persistence.png`** — records still present after closing and reopening the published app.

![Published app reopened: Load saved clicked](assets/clickloadsaved.png)
![Saved records still present after reopening](assets/persistence.jpg)

Caption: _The published app was closed and launched again from `publish\win-x64`; after clicking **Load saved**, the 5 saved BR-001 shipments (HUB-1001 to HUB-1005) were shown again, so the data persists between sessions._

**Clean-machine check (if done):** `refer to screenshot 17` — app running on a Windows x64 PC with no .NET
installed (proof: `dotnet --version` fails there). If not done, write: _Not performed — no suitable machine available._

---

## 6. AI assistance
_AI assistance (Claude, Anthropic) was used for analysis, code repairs, tests and (Gemini Deep Neon 4) for documentation drafts; the pair ran and verified everything above._
