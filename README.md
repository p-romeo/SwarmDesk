# SwarmDesk

An AI-powered Windows desktop organizer featuring a tailored organization interview and a 60fps fullscreen cursor swarm that moves your desktop icons and sorts files into clean spatial zones.

## Features
- **Live Desktop Inspection**: Reads Windows Desktop `SysListView32` icons and coordinates with multi-monitor & PerMonitorV2 DPI support.
- **AI Interview & Planning**: Supports **Anthropic Claude API**, installed **Claude Code CLI**, **Google Gemini**, **OpenAI**, **Ollama**, **LM Studio**, and custom **OpenAI-compatible** local servers, plus a built-in **Offline Smart** planner.
- **Encrypted Key Storage**: Stores per-provider API keys using Windows DPAPI (`CryptProtectData` / `CurrentUser`) with environment variable fallback.
- **60fps Cursor Swarm Overlay**: Click-through transparent overlay with Flock & Swoop, Orchestra Wave, and Vortex Spiral choreographies plus global `ESC` abort.
- **Snapshot & One-Click Undo**: Saves pre-run icon positions and file moves to `%LOCALAPPDATA%\SwarmDesk\snapshots\latest.json` for instant restore.

## Build & Publish
Requires .NET 9 SDK (`win-x64`):

```powershell
dotnet publish -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish
```
