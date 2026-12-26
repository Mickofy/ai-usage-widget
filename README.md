# AI Usage Widget

> **Unofficial community project.** Not affiliated with or endorsed by OpenAI or Google. This software depends on locally installed Codex CLI (`codex`) and Antigravity CLI (`agy`) interfaces that may change between versions.

A lightweight Windows utility for viewing your real Codex, Google Antigravity (`agy`), and Claude Code usage limits in a small floating desktop widget.

![AI Usage Widget preview showing Codex and Antigravity (AGY) cards](Assets/widget-preview-v4.png)

## Current behavior

The app uses a compact **floating widget** instead of a system-tray icon or taskbar overlay.

It shows:

- `5h Usage` — remaining percentage in the 5-hour window
- `Weekly` — remaining percentage in the weekly window
- hover tooltip with reset countdowns

The widget:

- lets you **tap/click anywhere on the card** to switch between enabled agents (**Codex**, **AGY**, and **Claude**) (and clears any active reset glow)
- lets you hide/show specific agents from the **Visible agents** submenu (so you only cycle through the agents you use)
- stays on top by default
- can be dragged anywhere with the left mouse button (without triggering a switch)
- remembers its position, active provider, and alert preferences between launches
- restores itself to a visible screen if monitor/layout settings change
- refreshes Codex and AGY usage automatically every 2 minutes
- updates reset countdowns every 30 seconds
- turns the provider icon **red** when `5h Usage` or `Weekly` reaches `0%`
- triggers **100% reset alerts** (even for the inactive provider) with a chime, a Windows tray notification, and a persistent monochrome glow until you click the widget
- prevents duplicate app instances
- has a **system tray icon** so you can always find it (left-click to bring it back on-screen; right-click for quick actions)
- automatically re-asserts topmost z-order and re-clamps onto visible screens after display or session changes
- relaunching the app brings the existing widget to the front instead of exiting silently
- has a right-click menu with:
  - Switch to AGY / Switch to Codex / Switch to Claude
  - Visible agents (Codex, AGY, Claude)
  - Size (Compact 85%, Small 100%, Medium 125%, Large 150%)
  - Refresh
  - Always on top
  - Reset alerts (100%)
  - Test alert
  - Reset position
  - Open log
  - Exit
- does not inject into or modify Windows Explorer

## Requirements

- Windows 10/11
- At least one supported CLI installed and signed in:
  - Codex CLI (`codex`)
  - Antigravity CLI (`agy`)
  - Claude Code (`claude`, optional — reads `%USERPROFILE%\.claude\.credentials.json`)
- .NET 8 SDK for development

Check:

```powershell
codex --version
agy usage --json
claude --version
dotnet --version
```

## Download for Windows

**Portable build:** Download the **AIUsageWidget-Windows-x64** artifact from a successful `main` run of [Windows build](https://github.com/Mickofy/ai-usage-widget/actions/workflows/windows-build.yml). Extract **the entire artifact folder**, not only its EXE, and launch `CodexUsageWidget.exe`.

- Requires **Windows 10/11 x64**, an installed and authenticated **Codex CLI**, and the **.NET 8 Desktop Runtime**. The CI build is framework-dependent; it does not bundle the .NET runtime.
- The portable download does not require the .NET SDK or running a PowerShell install script.
- The downloadable app is currently **unsigned** and has no automatic updater. Verify the GitHub source and avoid bypassing Windows security protections.
- `Install.cmd` and `install.ps1` are alternative **source-based** installers and create Start Menu **and auto-start** shortcuts. Read them before running. `uninstall.ps1` removes their installed copy and shortcuts.
- Build validation includes a Windows compile/publish and a deterministic, offline model smoke test; it does **not** confirm that every Codex CLI release supports the app-server endpoint.

## Privacy and portability

The app calls the Codex CLI found on the **current user's PATH**, uses that user's existing Codex login, and writes its own settings/logs under `%LOCALAPPDATA%\\CodexUsageWidget`. It does not use the author's personal Codex account, account credentials, or home folder.

Logs can contain error messages from the local Codex process; inspect and redact them before opening public issues. The app is intended for local use, not as a service to collect others' Codex authentication information.

## Run from source

```powershell
git pull
dotnet run
```

The widget appears near the bottom-right of the active screen the first time it runs. Drag it wherever you prefer; the position is saved locally.

Settings are stored under:

```text
%LOCALAPPDATA%\CodexUsageWidget\settings.json
```

## How it works

- **Codex:** Starts the local Codex App Server and reads rate-limit information through `account/rateLimits/read` (`300` minutes for the 5-hour window, `10080` minutes for the weekly window).
- **Antigravity (AGY):** Runs `agy usage --json` and reads the `5h` and `weekly` quota buckets.
- **Claude:** Reads the local Claude Code OAuth token from `%USERPROFILE%\.claude\.credentials.json` (or `CLAUDE_CONFIG_DIR`) and queries `https://api.anthropic.com/api/oauth/usage` for `five_hour` and `seven_day` utilization.

Missing windows are displayed as unavailable (`--`) rather than estimated.

## Publish an EXE

Run:

```powershell
.\publish.ps1
```

The framework-dependent published app is created under:

```text
bin\Release\net8.0-windows\publish\
```

Run:

```text
CodexUsageWidget.exe
```

Keep the files in the publish folder together.

## Logs

Diagnostic logs are written locally to:

```text
%LOCALAPPDATA%\CodexUsageWidget\app.log
```

You can also right-click the widget and choose **Open log**.

## Design principles

The widget intentionally stays simple:

- no administrator privileges
- no Explorer/taskbar injection
- no browser scraping
- no API key storage
- no background database
- no hidden tray dependency
- persisted settings limited to UI preferences

## Possible future improvements

- start automatically when Windows signs in
- low-usage notifications at 20%, 10%, and 5%
- optional percentage-only compact mode
- optional light theme
- usage history and trend

## Open source

Licensed under the [MIT License](LICENSE). Contributions are welcome. Do not upload session transcripts, credentials, login files, or personal logs to public issues.
