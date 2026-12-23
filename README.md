# SyncBridge

Free folder sync and backup software for Windows. SyncBridge backs up, mirrors or two-way syncs pairs of folders, by hand or
on a schedule. Either side can be a folder on this PC, a mapped drive (`Z:\Backup`), a USB drive, or a shared folder on
another computer or NAS (`\\NAS\Photos`).

![The Jobs screen, with three sample jobs](screenshots/jobs-light.png)

## Install

1. Download `SyncBridge-Setup-1.0.1.exe` from the [latest release](https://github.com/scottbrock99/SyncBridge/releases/latest).
2. Run it. It installs for your Windows account without needing an administrator, or for all users if you choose that.

The installer isn't code-signed, so Windows SmartScreen may show "Windows protected your PC". Choose **More info**, then
**Run anyway** if you trust this download. The release notes list the file's SHA-256 hash, which you can compare with
`Get-FileHash` in PowerShell.

**Requirements:** 64-bit Windows 10 (version 1809 or newer) or Windows 11, and the Microsoft Edge WebView2 runtime. Up-to-date
Windows 10 and 11 already include it, and the installer warns you if it's missing. You don't need to install .NET.

## What has and hasn't been tested

Copying, mirroring, two-way sync, schedules and the archive are covered by automated tests on local folders. A shared folder
path on the same PC has also been tried. These haven't been tested yet:

- A real NAS or another computer's share, including saved share logins
- USB drives, including the "when both folders become reachable" schedule
- Installing 1.0.1 over 1.0.0

Keep a separate backup of anything important, and use **Analyze** before the first sync of a new job.

## Using it

- **New job.** Pick the two folders and how they sync:
  - **Backup:** copies new and changed files from the left to the right. It never deletes anything on the right.
  - **Mirror:** makes the right an exact copy of the left, including removing files that aren't on the left.
  - **Two-way:** copies changes in both directions. If a file changed on both sides, the newer one wins.
    The first two-way run only copies files. It never deletes anything until SyncBridge has a record of both sides.
- **Analyze** lists every copy and removal without changing anything. Click **Sync now** from there, or click **Sync** on the job.
- **Network shares:** use a path like `\\NAS\Backup\Photos`. If the share needs a login, a user name and password
  box appears. The password is encrypted for your Windows account (DPAPI) and stored only in `jobs.json`.
  **Test** checks that the path can be reached.
- **Nothing is lost for good.** Files that a sync replaces or removes go into a hidden `_SyncBridge_Archive\<date>` folder
  on that side. They're cleaned up after 30 days by default (you can change this under Options).
- **Safety check.** An automatic run that would remove more than 50% of a side's files stops with "Needs review".
  This protects you when a drive comes back empty or a share is pointed at the wrong place. Analyze the job to see why,
  then use **Sync anyway** if the removals are correct.

## Scheduling (Schedule tab)

- **On a timer:** every N minutes or hours, daily at a time, or weekly on chosen days.
  **Run missed times** catches up on a run that was missed while the PC was off.
- **When SyncBridge starts.** SyncBridge waits 20 seconds first, so the network and mapped drives have time to connect.
- **When both folders become reachable:** good for USB drives and NAS devices that aren't always on. SyncBridge checks once a minute.
- **When files change:** watches the folders and syncs a few seconds after changes stop.

Schedules keep running from the tray icon after you close the window. **Start with Windows** (in Settings) starts
SyncBridge in the tray when you sign in. **Automatic runs** in the sidebar pauses or resumes every schedule. The tray menu has the same option.

## Updates

**About** in the sidebar or the tray menu shows the version, credits and a **Check for updates** button. It asks GitHub for the
newest release and shows what's new. **Get the update** opens the release page in your browser; SyncBridge never downloads or
installs anything by itself. **Check for updates once a day** in Settings is off until you turn it on. A check sends only the app's name and version.

## Where things are kept

`%APPDATA%\SyncBridge` holds the following:

- `jobs.json` and `settings.json`
- `history.json`
- `state\` stores the two-way sync records for each job
- `logs\<job>\` keeps the last 50 run logs per job
- `app.log` records unexpected errors

## Screenshots

| Light | Dark |
| --- | --- |
| ![Jobs, light](screenshots/jobs-light.png) | ![Jobs, dark](screenshots/jobs-dark.png) |
| ![About box, light](screenshots/about-light.png) | ![About box, dark](screenshots/about-dark.png) |
| ![Settings, light](screenshots/settings-light.png) | ![Settings, dark](screenshots/settings-dark.png) |

## Building it yourself

You need the .NET 10 SDK and Inno Setup 6.3 or newer. Double-click **build-installer.cmd**. It runs the engine tests, publishes
the app and builds `installer\output\SyncBridge-Setup-1.0.1.exe`.

To run only the tests: `dotnet test tests\SyncBridge.Core.Tests`

The screens use the daisyUI component kit, shown in a WebView2 window. The syncing, scheduling and tray icon are regular
.NET 10 code. The built `app.css` is included, so you only need Node.js if you change the interface styles.

## Project layout

```
src/SyncBridge.Core/      Sync engine: scanning, planning, copying, archive, schedules (no Windows dependencies)
src/SyncBridge/           Windows app: WPF window + WebView2, tray icon, share logins, startup
src/SyncBridge/wwwroot/   The daisyUI interface (index.html, app.js, app.css)
tests/                    Engine tests (dotnet test)
ui/                       Tailwind + daisyUI source; run ui\build-css.cmd after changing the interface
installer/                Inno Setup script
screenshots/              Pictures of the app with sample data
docs/                     Design notes
```

## License

SyncBridge is released under the [MIT License](LICENSE). The licenses of the software it's built with are in
[third-party-notices.txt](src/SyncBridge/wwwroot/third-party-notices.txt), and in the app under **About > License texts**.
