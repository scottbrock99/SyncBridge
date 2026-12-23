# SyncBridge Implementation Plan

**Goal:** GoodSync-style Windows sync app with scheduling and a daisyUI interface.
**Architecture:** `SyncBridge.Core` (net10.0 library: jobs, scan, plan, execute, schedule) + `SyncBridge`
(net10.0-windows WPF shell hosting WebView2 page `wwwroot/index.html`, tray, scheduler service, NAS
logins) + `SyncBridge.Core.Tests` (xUnit). UI ↔ C# via `chrome.webview.postMessage` JSON `{id,cmd,args}` → `{id,ok,result|error}` plus pushed events `{event,data}`.
**Tech Stack:** .NET 10, WPF, Microsoft.Web.WebView2, WinForms NotifyIcon, System.Security.Cryptography.ProtectedData, Tailwind 4 + daisyUI 5, Inno Setup 6.3.
**Spec:** docs/2026-12-17-syncbridge-design.md

## Global Constraints
- .NET 10 SDK; self-contained win-x64; Windows 10 1809+ (10.0.17763).
- Data root `%APPDATA%\SyncBridge`; archive folder name `_SyncBridge_Archive`; state/temp names excluded from scans.
- Time tolerance 2 s; archive retention default 30 days.
- UI works offline (no CDN).

## Review Focus
1. Two-way first run (no state): file only on one side must be copied, never deleted. → test `TwoWay_FirstRun_CopiesBothWays_NoDeletes`.
2. Side unreachable (NAS off): job must fail with a clear message and NOT treat everything as deleted. → test `Mirror_MissingDestinationRoot_Creates_But_MissingSource_Fails`.
3. Same file changed on both sides → newer wins, loser archived. → test `TwoWay_Conflict_NewerWins_LoserArchived`.
4. Locked/in-use file → that file logged as error, rest of run continues. → test `Executor_ErrorOnOneFile_ContinuesOthers`.
5. Schedules across day/week boundaries and DST-free local time. → tests in `ScheduleTests`.

## Tasks
1. **Core models + JSON store** — `Models.cs` (SyncJob, Endpoint, SyncMode, Filters, Schedule, ScheduleKind), `JobStore.cs` (Load/Save jobs.json, settings.json).
2. **Scanner + filters** — `Scanner.Scan(root, Filters) -> Dictionary<string, FileEntry>` (relative path, case-insensitive), glob matcher `Glob.IsMatch`.
3. **Planner** — `Planner.Plan(job, left, right, SyncState? state) -> SyncPlan` (list of `SyncAction{Kind: CopyLR/CopyRL/DeleteL/DeleteR/Conflict→resolved, Path, Reason}`); Review Focus 1, 3.
4. **Executor + archive + state** — `Executor.RunAsync(job, plan, progress, ct) -> RunResult`; temp-then-rename copy; archive before overwrite/delete; save `SyncState` after; purge archives. Review Focus 2, 4.
5. **Schedule** — `ScheduleCalc.NextRun(Schedule, DateTime lastRun, DateTime now) -> DateTime?`. Review Focus 5.
6. **SyncService** — Analyze/Sync orchestration, job status, run log files, events.
7. **UI** — Tailwind/daisyUI build to `wwwroot/app.css`; `index.html`, `app.js` (job list, editor modal with schedule tab, analyze preview table, progress, history/logs, settings).
8. **Windows shell** — MainWindow (WebView2, virtual host `app.local`), Bridge command dispatch, folder picker, tray icon, SchedulerHost (30 s tick, watchers, reachability), NetworkConnector (WNetAddConnection2 + DPAPI), Startup registry, single instance.
9. **Packaging** — icon, .iss, build-installer.ps1/.cmd, README.
10. **Verify** — tests pass, Windows project compiles, UI screenshots checked.
