# AgyDeck

Floating Windows desk companion & quick task deck for **Google Antigravity** (`agy.exe`), inspired by the 90s/early-2000s Office Assistant in a modern broadsheet editorial shell.

## What it does
- **Always-on-top transparent corner companion** (`Clip-98`, `Agy Spark`, `ByteBot`, `Focus Orb`) with cursor-tracking eyes, natural blinking, breathing sway, working progress ring, badge counts, sleepy Quiet mode, drag-and-edge-snap across monitors, and drag-and-drop file assignment directly onto the mascot.
- **Non-focus-stealing speech bubbles** with subtle progress whispers, completion summaries, hover pause, click-to-open, plus optional Windows tray toast notifications and gentle synthesized sound cues (`Soft chime`, `Retro blip`, or silent).
- **Expandable command drawer** (`Click` or global hotkey `Ctrl+Alt+Space`):
  - **Tasks**: Assign parallel Antigravity tasks with model selector (`agy models`), mode (`Auto`, `Edits`, `Plan`, `Sandbox`), working folder picker, file/image attachments (`Ctrl+V` clipboard images supported), live elapsed timers, streaming activity logs, Markdown rendering (headings, tables, code blocks with Copy, clickable links), multi-turn follow-up replies, retry/cancel/pin/delete.
  - **Threads**: Browse and search saved `agy` CLI conversations and resume them in AgyDeck or terminal (`agy -r <id>`).
  - **Quota**: Live Gemini & Claude/GPT 5-hour/weekly remaining bars from `agy usage` plus local session stats.
  - **Settings**: 4 companion personas, 3 themes (`Paper`, `Carbon`, `Classic 98`), Always-on-Top, Auto-hide in fullscreen apps/video, Quiet / DND, Start with Windows, scale/opacity/bubble sliders, notification verbosity, global hotkey, shared CLI server controls.
- **Single-file portable EXE** (~272 KB), standard user (`asInvoker`, no UAC prompt), zero external DLL downloads.

## Build
```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\generate-icon.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1
```
Output: `..\AgyDeck\AgyDeck.exe`

## Local Data
Stored in `%LocalAppData%\AgyDeck\` (`settings.json`, `tasks.json`, `attachments\`, `app.log`).
