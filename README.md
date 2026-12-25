# AgyDeck

Cross-platform floating desk companion and quick task deck for **Google Antigravity** (`agy`) — built natively for **Windows (C# / WPF)** and **macOS (Swift / AppKit)** over persistent ACP JSON-RPC and the Gemini API.

## Highlights

- **Always-on-top corner companion** (`Clip-98`, `Agy Spark`, `ByteBot`, `Focus Orb`) with cursor-tracking eyes, natural blinking, progress ring, badge counts, sleepy Quiet/DND mode, multi-monitor edge snapping, and drag-and-drop file assignment.
- **Non-focus-stealing speech bubbles** with live progress updates, completion summaries, hover-to-pause, optional tray notifications, and subtle synthesized sound cues.
- **Expandable command drawer (`Ctrl+Alt+Space` / click):**
  - **Tasks:** Run parallel Antigravity tasks over a persistent warm `agy acp` daemon (with automatic CLI fallback), model/mode selector (`Auto`, `Edits`, `Plan`, `Sandbox`), screen-snip & clipboard image attachments (`Ctrl+V`), live streaming logs, Markdown rendering, and multi-turn follow-ups.
  - **Threads:** Search saved Antigravity CLI conversations and resume them in-app or in a terminal.
  - **Quota & Telemetry:** Live model usage bars (`agy usage`), TTFT, and local session stats.
  - **Settings:** 4 personas, 3 themes (`Paper`, `Carbon`, `Classic 98`), fullscreen auto-hide, Quiet/DND mode, opacity/scale controls, and customizable global hotkey.
- **Minimal footprint:** Single-file portable Windows EXE (`asInvoker`, no UAC, software rendering with 0% idle GPU) and universal macOS app (`arm64` + `x86_64`).

## Downloads

Pre-built macOS universal DMGs and Deck Series releases are available on [GitHub Releases](https://github.com/turantoprakbilge/AgyDeck/releases) and the [DeckApps Storefront](https://turantoprakbilge.github.io/DeckApps/).

## Build from Source

### Windows (C# / WPF)
```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\generate-icon.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1
```
Output: `..\AgyDeck\AgyDeck.exe` (local data stored in `%LocalAppData%\AgyDeck\`).

### macOS (Swift / AppKit)
Native macOS sources and packaging scripts live under [`macos/`](macos/). Universal DMG builds are automated via GitHub Actions.

## License

MIT — see [LICENSE](LICENSE).
