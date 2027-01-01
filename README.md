<p align="center"><img src="docs/images/banner.svg" width="100%" alt="Rusty Boot: Explore Windows startup timing and slowdowns"></p>
<h1 align="center"><img src="docs/images/icon.svg" width="40" height="40" align="middle" alt=""> Rusty Boot</h1>
<p align="center">
  <a href="https://github.com/rusty-win-tools/Boot/actions/workflows/windows.yml"><img src="https://github.com/rusty-win-tools/Boot/actions/workflows/windows.yml/badge.svg?branch=main" alt="Windows CI and release"></a>
  <a href="https://github.com/rusty-win-tools/Boot/actions/workflows/security.yml"><img src="https://github.com/rusty-win-tools/Boot/actions/workflows/security.yml/badge.svg?branch=main" alt="Repository security"></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-blue" alt="MIT license"></a>
</p>
<p align="center"><a href="#windows-downloads">Install</a> &middot; <a href="#read-a-history">Read a history</a> &middot; <a href="#shortcuts">Shortcuts</a> &middot; <a href="#privacy">Privacy</a> &middot; <a href="#build">Build</a> &middot; <a href="https://github.com/rusty-win-tools/Boot/blob/main/docs/images/icon.ico?raw=true">Windows icon</a></p>

Boot reads Windows startup measurements on demand. See the time to reach the desktop, compare how long Windows took to settle, and investigate apps, services and drivers that Windows identified as slower than expected.

## Windows downloads

Choose the download that matches **Settings > System > About > System type**. No GitHub account is required.

| Your PC | Installer | Portable |
| --- | --- | --- |
| Intel or AMD (x64) | [Install x64](https://github.com/rusty-win-tools/Boot/releases/latest/download/Boot-windows-x64.msi) | [x64 ZIP](https://github.com/rusty-win-tools/Boot/releases/latest/download/Boot-windows-x64.zip) |
| Windows on Arm (ARM64) | [Install ARM64](https://github.com/rusty-win-tools/Boot/releases/latest/download/Boot-windows-arm64.msi) | [ARM64 ZIP](https://github.com/rusty-win-tools/Boot/releases/latest/download/Boot-windows-arm64.zip) |

- **Installer:** Close the app before updating. Run the MSI, then open **Rusty Boot** from Start. It installs for your account only. Uninstall in **Settings > Apps** without removing your data or portable copies.
- **Portable:** Extract the **entire ZIP** into a new folder and run `Boot.exe`. Keep `rusty-boot-engine.exe`, the runtime, resources and subfolders together.

Both formats contain the WinUI 3 app, its local Rust engine, .NET and the Windows App SDK.
`Boot.exe` alone is not a portable copy. To check the download in PowerShell, run
`Get-FileHash .\Boot-windows-x64.msi -Algorithm SHA256`, replacing the filename with your MSI or ZIP.
Compare the hash with the entry in [SHA256SUMS.txt](https://github.com/rusty-win-tools/Boot/releases/latest/download/SHA256SUMS.txt) from the same release.

## Read a history

Choose **Read this PC** to query up to 1,500 of the newest Diagnostics-Performance / Operational events 100–103. No boot trace or monitoring service is installed. **Open** and drag-and-drop accept one Boot JSON report or an event XML document from a single PC (up to 5,000 relevant events and 24 MiB). Binary `.evtx` and rendered text are not XML.

**Export** saves either a complete normalized JSON report for Boot or a spreadsheet-friendly CSV of all boot timings in milliseconds. Empty fields mean unavailable, not zero. A new successful scan or import replaces the in-memory report.

## Compare two startups

**Overview** compares the latest total with the median available among the previous five boots. Switch between the total and main-path/post-boot chart. **History** filters by date, boot number, Windows degradation flag, post-install status and linked observations. Open a row for recorded phases. Choose **Set as baseline A**, then another boot as target B, or select both on **Compare**. Positive B minus A means slower. Hover for exact milliseconds.

Main path covers reaching the desktop. Post-boot includes subsequent activity before Windows settles. Subphases can overlap and should not be added together. Select a timing for millisecond and relative change. Expand **Compare linked startup delays** to compare peak extra time per item on the two boots; missing observations are not zero. Compare similar sign-ins and restart types. Firmware time is outside these measurements.

## Investigate startup impact

Filter **Startup impact** by name, publisher or event type: application (101), driver (102) or service (103). Peak and median extra time use Windows' `DegradationTime`, not an estimate of time saved by disabling an item. Recurrence counts distinct linked boots. Associations use a unique activity ID, then an incident within two seconds of boot start, then a unique recorded boot window capped at 30 minutes. Event write time alone is insufficient.

**Open Windows Startup Apps** opens Settings on this PC, even for an imported report. Boot never changes startup configuration. If you choose to experiment, review one familiar nonessential app at a time and compare several similar restarts. Leave security tools, drivers and unknown services alone.

## Shortcuts

F5 or Ctrl+R reads this PC; Ctrl+O opens; Ctrl+E exports JSON; Ctrl+1–5 changes views; Ctrl+F searches History or Startup impact; Tab and Enter select controls and rows; Esc closes details; Ctrl+B toggles the sidebar.

## Privacy

Boot analysis runs offline without elevation. The read-only local query uses Windows `wevtutil`. History stays in memory unless exported. JSON includes UTC times, event and activity identifiers, timings, names, publishers and versions; computer names and executable path fields are excluded. Treat these files as private. Local appearance preferences live under `%LOCALAPPDATA%\Rusty\Boot.WinUI`.

## Troubleshooting

If access is blocked or the channel is empty, open an earlier report. Check Event Viewer for **Applications and Services Logs → Microsoft → Windows → Diagnostics-Performance → Operational**. Export XML rather than EVTX. The Guide reports skipped or unlinked records. If the Settings button is unavailable, search Windows Settings for Startup Apps.

## Limitations

Windows 10 or 11 must retain the relevant events. Channel policy, log rotation, updates, Fast Startup and missing fields affect coverage. Timestamps are UTC. Windows may not log every start or delay, and an association is not proof of causation. Grouping by item type and name can combine different installations.

## App updates

**App updates > Check for updates** compares this copy with the latest stable release on GitHub.
Turn on **Check automatically** for daily checks while the app is open and an in-app notice for each new version.
Checks are optional and off by default. They request only this app's public release address, never upload
your files or install anything. Check preferences and results are saved locally.

## Worksets and offline guide

Open **Worksets** from the sidebar or press **Ctrl+Alt+J**. Search page names,
saved worksets and the built-in guide. Press Enter to open the first matching page.
Choose **Build**, add pages in the order you use them, rearrange the steps and
save a named workset. Reopen it under **Saved** and choose a step to go there.
Press **Ctrl+Alt+J** again to pick up at the next step. A step changes the view;
it never automatically runs a command. Up to 24 worksets are stored locally in
`worksets.txt` alongside appearance settings.

To reuse inputs, drop them into the app first. **Attach last drop** adds up to
64 local paths to a draft. Saving records the paths in plain text, not the files
or unsaved changes. Review the list and use **Open inputs in this view** to send
it through the normal drop handler. Existing format and item limits still apply.
Removing a workset never removes source files.

From Hub or a shortcut, `Boot.exe --handoff "C:\Example\Startup.xml"` uses the same import flow as a drop. Open one event XML document or Boot JSON export. No live event query runs.

## WinUI 3 and local builds

The Windows downloads use WinUI 3 and a local Rust engine. Settings and
Worksets live in `%LOCALAPPDATA%\Rusty\Boot.WinUI`, separate from the classic app.

For a framework-dependent build, use the .NET 10 SDK, Windows App Runtime 2, stable Rust
for MSVC, Visual C++ tools and the Windows SDK:

```powershell
dotnet build .\winui\RustyBoot.csproj -c Release -r win-x64 -p:Platform=x64
cargo test --locked --release --manifest-path .\winui\engine\Cargo.toml
```

Open `Boot.exe` in the build output. Keep `rusty-boot-engine.exe` and
the other output files beside it. Press **Ctrl+Alt+J** for Worksets and help.

For a self-contained build, run `.\release.ps1` from the repository root.
It checks the Rust engine, publishes the WinUI project and verifies the ZIP
under `dist`. The root Cargo project also contains the classic interface.
GitHub Actions builds x64 and ARM64, checks the installers against the ZIPs,
and publishes both formats and checksums only for the PR merge at the tip of `main`.

## Build

Use current stable Rust MSVC, Visual Studio C++ build tools and the Windows SDK. `cargo test --locked` runs synthetic fixtures. Run `.\release.ps1` from the repository root for a release build.

### Build the Windows installer

From the repository root in PowerShell 7.3 or later, with the .NET 10 SDK:

```powershell
.\release.ps1 -Architecture x64
.\installer\build.ps1 -Architecture x64
```

Use `arm64` in both commands for Windows on Arm. The installer script restores WiX 5.0.2
in a temporary folder and checks every installed file against the ZIP before writing
the MSI to `dist`.
