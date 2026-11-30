# RouteWatch — Performance Task 6 (ITSD81)

**Pair:** CLAIRE JASPER MANCAWAN | SHEKINAH MYRRH SOLON  
**Repository:** https://github.com/Jasphel/MandS_Routewatch

RouteWatch is an Avalonia/MVVM desktop app that retrieves shipments from the HubLink service, stores them in local
SQLite (EF Core), shows/filters/summarizes them and exports the displayed rows to CSV. This submission repairs the
supplied starter (architecture unchanged), implements TC-01 – TC-08 in xUnit, and documents verification.

## Requirements
Windows x64, .NET 10 SDK (or Visual Studio with .NET desktop development), NuGet access for the first restore.

## Build, test, run
```powershell
Set-Location '<folder containing RouteWatch.sln>'
dotnet restore RouteWatch.sln
dotnet build RouteWatch.sln -c Release
dotnet test RouteWatch.sln -c Release          # no live API needed; uses fake HTTP + temp SQLite databases (47 tests)
dotnet run --project RouteWatch.Desktop
```
Expected result of `dotnet test`: `total: 47, failed: 0, succeeded: 47, skipped: 0`.

## Configuration
`RouteWatch.Desktop/appsettings.json` (copied next to the executable, also in the published folder):
```json
{ "ApiBaseAddress": "http://127.0.0.1:5080", "DefaultBranch": "BR-001" }
```
Both values can also be edited in the window for the current session. **Load saved** browses local data;
**Refresh from service** retrieves and synchronizes. A missing/invalid file or value is reported in the status bar.
Local data: `%LOCALAPPDATA%\RouteWatch-Student\shipments.db`.

To use the instructor's service locally: run `Start-HubLink.cmd` (or `Start-HubLink-5081.cmd` if 5080 is busy),
keep it open, and use `http://127.0.0.1:5080` (or `:5081`). **Use delay test (MA-01)** sends the refresh to the
10-second delay endpoint; clear it afterwards. (The HubLink service is instructor-provided and is not part of this
submission.)

## Publish (self-contained, Windows x64)
```powershell
dotnet publish .\RouteWatch.Desktop\RouteWatch.Desktop.csproj -c Release -r win-x64 --self-contained true -o .\publish\win-x64
```
Copy the **entire** `publish\win-x64` folder; run `RouteWatch.Desktop.exe` (no separately installed .NET needed).
The published application is included in the submitted zip under `publish\win-x64`.

## What was repaired
| # | Defect in the starter | Repair |
|---|---|---|
| 1 | `GetBranchAsync` returned every branch's rows (no branch filter) | Filters by `BranchCode` |
| 2 | Refresh always *inserted* → duplicates on every refresh | Upsert by (branch, tracking number); unique index; never deletes absent rows |
| 3 | Non-success HTTP status was processed as if successful | Non-2xx → `HttpRequestException`, nothing written |
| 4 | Invalid JSON returned `0` ("success") | → `InvalidDataException`; whole payload validated before any write |
| 5 | In-transit summary counted *Delivered* | Counts `InTransit` |
| 6 | CSV `Escape` was a no-op | RFC 4180 quoting for `,` `"` CR LF |
| 7 | Existing v1 databases already hold duplicates | `InitializeAsync` keeps the newest copy per shipment and adds the unique index |
| 8 | Config problems were overwritten by the startup "Showing saved records" message; timeouts/connection errors gave raw framework text | Startup config notice shown with the first message; clear "did not respond in time" / "NOT updated" messages |

## Tests
`RouteWatch.Tests/ShipmentTests.cs` — TC-01…TC-08 (several test methods per case, prefixed `TC01_`…`TC08_`),
plus regression checks. `ViewModelTests.cs` — automated support for MA-01 (busy state, no overlapping refresh,
honest failure/timeout messages). Fixtures were not modified.

## Verification and evidence
- `VERIFICATION.md` — test and verification record (TC-01 – TC-08, MA-01, MA-02, known limitations).
- `VERIFICATION(media).md` — screenshot evidence (images in the `assets` folder).

## Acknowledgement
AI assistance (Claude, Anthropic) was used to analyze the starter, draft the repairs and the xUnit tests, and draft this
documentation. The pair is responsible for reviewing, running and understanding the submitted work.
