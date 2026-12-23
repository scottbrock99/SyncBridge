# SyncBridge — design (2026-12-17)

## Intent
A personal GoodSync-style Windows app that keeps pairs of folders in sync: local folders,
mapped drives, and shares on other PCs / NAS devices (`\\NAS\share`). The source is open to change. Scheduling is required.
UI must use the daisyUI component library.

## Goals
- Jobs: left side + right side, each a local path, mapped drive or UNC path (optional saved NAS login).
- Modes: **Backup** (L→R, new/changed only), **Mirror** (L→R, also deletes extras on R), **Two-way**.
- **Analyze** shows every planned copy/delete/conflict before **Sync** runs.
- Two-way: a per-job state file remembers the last synced file list so the app can tell "new" from
  "deleted". Conflicts (changed on both sides): newer file wins; the losing version goes to the archive.
- Nothing lost for good: overwritten/deleted files move to `_SyncBridge_Archive\<timestamp>\` on that
  side; archives older than N days (default 30) are purged.
- Filters: exclude patterns (`*.tmp`, `Thumbs.db`, folder names), optional include patterns.
- Scheduling, per job: manual; every N minutes/hours; daily at a time; weekly on chosen days at a time;
  at app start/logon; when the source/destination becomes reachable (drive plugged in / NAS online);
  real-time (local file changes, debounced).
- Tray icon keeps schedules running when the window is closed; "Start with Windows" setting.
- Logs per run; history view.
- Installer (Inno Setup, per-user install, build-installer.cmd).

## Non-goals
Cloud services (Google Drive, S3, etc.), a remote agent on other PCs, block-level/delta copying,
versioning UI beyond the archive folder.

## Anti-goals
Deleting or overwriting data without a recoverable copy. Silent failures (errors must show in the
log and job status). A UI that needs internet to work.

## Approaches considered
1. **WPF + WebView2 hosting a daisyUI page, C# engine** — chosen. daisyUI is a web CSS kit, so the
   screens are HTML rendered by Edge WebView2 (built into Win10/11); sync, scheduling, tray and NAS
   logins stay native C#, matching the existing .NET 10 toolchain and installer.
2. Electron/Tauri app — rejected: new toolchain, larger install, engine in JS/Rust.
3. Native WPF with a Fluent theme — rejected: can't use daisyUI, which is a requirement.

## Decisions (builder's calls, stated)
- .NET 10, self-contained win-x64, Inno Setup installer; same layout as Return Label Printer.
- Engine in a separate cross-platform library (`SyncBridge.Core`) with unit tests.
- Change detection: size + last-write time (2-second tolerance for FAT/NAS); optional hash compare.
- Copies go to a temp file then rename, so an interrupted copy never leaves a half file.
- NAS credentials: stored encrypted with Windows DPAPI (current user); connected via `WNetAddConnection2`.
- Data in `%APPDATA%\SyncBridge` (jobs.json, settings.json, state\, logs\).
- daisyUI 5 + Tailwind 4 compiled at build time into one CSS file shipped with the app.
- Light/dark theme toggle.
