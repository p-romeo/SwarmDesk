<div align="center">
  <img src="Assets/SwarmDesk.png" alt="SwarmDesk Icon" width="128" />
  <h1>SwarmDesk</h1>
  <p><strong>AI-powered Windows 11 desktop organizer with a 60fps animated cursor swarm.</strong></p>

  <p>
    <a href="https://p-romeo.github.io/SwarmDesk/"><strong>Live Landing Page &amp; Interactive Demo</strong></a>
    &bull;
    <a href="https://github.com/p-romeo/SwarmDesk/releases/latest"><strong>Download Latest Release (v1.0.0)</strong></a>
  </p>

  <p>
    <img src="https://img.shields.io/badge/Windows-10%20%2F%2011%20x64-0078D4?style=flat-square&logo=windows" alt="Windows 10/11 x64" />
    <img src="https://img.shields.io/badge/.NET-9.0%20WPF-512BD4?style=flat-square&logo=dotnet" alt=".NET 9 WPF" />
    <img src="https://img.shields.io/badge/UI-WPF--UI%20Fluent%202%20Mica-60CDFF?style=flat-square" alt="WPF-UI Fluent 2 Mica" />
    <img src="https://img.shields.io/badge/Overlay-60fps%20DWM%20Glass-34D399?style=flat-square" alt="60fps DWM Glass" />
  </p>
</div>

<p align="center">
  <img src="docs/assets/video-poster.png" alt="SwarmDesk 60fps Cursor Swarm Organizing Desktop Icons" width="100%" />
</p>

---

**SwarmDesk** inspects your live Windows desktop, runs a quick AI-generated interview tailored to the files and folders you actually have, previews your new layout on a 2D multi-monitor map, and then minimizes to unleash a **60fps swarm of glowing mouse cursors** that physically carry your icons and sort loose files into clean folders and spatial zones.

## Features

- **Real Windows Desktop Control**: Reads and animates `explorer.exe`'s live `SysListView32` icons (`LVM_GETITEMPOSITION` / `LVM_SETITEMPOSITION32`) with batched `WM_SETREDRAW` updates and automatic `LVS_EX_SNAPTOGRID` handling so icons glide smoothly without scattering.
- **Tailored AI Interview & Blueprint**: Generates 3–5 context-aware questions from your scanned desktop inventory, then builds a non-overlapping folder + spatial zone plan (`LayoutSolver`).
- **60fps Transparent DWM Overlay**: Hardware-accelerated click-through overlay (`WS_EX_TRANSPARENT`) with three choreographies (**Flock & Swoop**, **Orchestra Wave**, **Vortex Spiral**), three speeds (**Cinematic**, **Balanced**, **Brisk**), pickup/drop ripples, arrival sparkles, and global `ESC` abort.
- **Native Windows 11 Fluent UI (`WPF-UI`)**: Genuine `FluentWindow` with Mica backdrop, native `TitleBar` Snap Layouts, centered Settings / Wizard flow, `CardControl`/`CardExpander` sections, `InfoBar` alerts, native `ContentDialog`s, and automatic **System / Light / Dark + Windows Accent** sync.
- **Multi-Monitor & 200% High-DPI Ready**: Supports **Keep Per Monitor**, **Span Across Displays**, **All on Primary**, or targeting any specific display—including negative-X secondary monitors and mixed DPI scales.
- **Arrange-Only Mode & Persistent Undo**: Optionally arrange icons into spatial zones without moving files into folders, and restore any run (moved files + exact original `(X, Y)` positions) via `%LOCALAPPDATA%\SwarmDesk\snapshots\latest.json`.

---

## How It Works

1. **Scan Desktop** — Enumerates live desktop icons across all monitors, detects Windows *Auto arrange icons*, and categorizes Documents, Images, Media, Code, Archives, Shortcuts, Folders, and System Icons.
2. **AI Interview** — Uses your chosen AI provider (or built-in **Offline Smart** planner) to ask how hands-on to be, which spatial layout fits your workflow, and which smart folders to create.
3. **Preview & Confirm** — Displays a live 2D multi-monitor mini-map with flight paths, folder targets, animation style/speed controls, and an **Arrange icons only** toggle.
4. **Release the Swarm** — Minimizes cleanly, creates target folders, animates your real icons into place at 60fps with glowing cursors, commits file moves cleanly, and saves a full undo snapshot.

---

## Supported AI & Local LLM Providers

| Provider | Model Fetching | Authentication / Storage | Notes |
|---|---|---|---|
| **Offline Smart** | Built-in | None required | Instant zero-network heuristic planner |
| **Claude Code CLI** | Built-in presets | Uses your local `claude.exe` login | Auto-detected from `PATH` / `%USERPROFILE%\.local\bin` |
| **Anthropic Claude API** | Live `/v1/models` | Windows DPAPI or `ANTHROPIC_API_KEY` | Supports Claude Sonnet / Opus / Haiku |
| **Google Gemini** | Live `/models` | Windows DPAPI or `GEMINI_API_KEY` / `GOOGLE_API_KEY` | JSON-mode structured planning |
| **OpenAI** | Live `/v1/models` | Windows DPAPI or `OPENAI_API_KEY` | Structured JSON output |
| **Ollama** | Live `/api/tags` | None required | Auto-detected at `localhost:11434` |
| **LM Studio** | Live `/v1/models` | Optional | Auto-detected at `localhost:1234/v1` |
| **OpenAI-Compatible** | Live `/v1/models` | Optional | Auto-probes `llama.cpp`, `Jan`, `GPT4All`, `KoboldCpp`, `Text Gen WebUI` |

> **Security:** API keys entered in **AI & LLM Settings** are encrypted per Windows user via **Windows DPAPI** (`CryptProtectData` with `CRYPTPROTECT_UI_FORBIDDEN`) in `%LOCALAPPDATA%\SwarmDesk\settings.json`. Plaintext keys are never written to disk.

---

## Quick Start

### Option 1: Download Standalone Executable
1. Download **`SwarmDesk.exe`** from the [Latest Release](https://github.com/p-romeo/SwarmDesk/releases/latest) (`win-x64`, self-contained single-file).
2. If Windows **Auto arrange icons** is enabled, right-click your Desktop → **View** → uncheck **Auto arrange icons** so icons can settle freely into zones.
3. Launch `SwarmDesk.exe`, pick your theme/AI provider in **AI & LLM Settings** (or use **Offline Smart** out of the box), and try **Arrange icons only** first for an instant spatial preview.

### Option 2: Build from Source

Requires the [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0) on Windows (`win-x64`):

```powershell
git clone https://github.com/p-romeo/SwarmDesk.git
cd SwarmDesk

# Build & run read-only diagnostics
dotnet build -c Release
.\bin\Release\net9.0-windows\SwarmDesk.exe --self-test

# Publish standalone single-file x64 executable
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish
```

Run the E2E UI test suite:

```powershell
dotnet test tests\SwarmDesk.E2ETests\SwarmDesk.E2ETests.csproj -c Release
```

---

## Project Structure

```text
SwarmDesk/
├── Assets/                  # Multi-resolution app icon (.ico & .png)
├── Models/                  # DesktopItem, InterviewModels, MonitorInfo, OrganizationPlan
├── Overlay/                 # 60fps DWM transparent SwarmOverlayWindow, SwarmCanvas, SwarmAgent
├── Services/                # Win32Native, DesktopIconService, DesktopScanner, MonitorService,
│                            # LayoutSolver, LlmService, HeuristicPlanner, SecretStore, ThemeService, SnapshotService
├── UI/                      # WPF-UI FluentWindow MainWindow (Scan, Interview, Preview, Complete, Settings)
├── docs/                    # GitHub Pages landing site + interactive browser swarm demo + launch video
└── tests/SwarmDesk.E2ETests # 125-test 4-tier WPF E2E & visual verification suite
```
