# Cbubble

Claude Code usage in the Windows taskbar.

<p align="center">
  <img src="docs/gauge.png" width="150" alt="The Cbubble gauge in the taskbar: 5h at 42%"><br>
  <em>A small widget sits next to the tray — here the round gauge, showing one Claude usage limit.</em>
</p>

- **Taskbar widget** (next to the tray): a round gauge showing one limit's percentage, or a two-row strip showing two limits as small bars. The gauge keeps a single percentage in the middle and a ring that fills and changes colour (green → amber → red); the percentage turns green while a session is working. Switch style from the gear in the card.
- **Card** (click the widget): from the gear (top-right) choose the style, a light or dark theme for the widget and the card, and the language (English or French); pick which limit(s) the widget shows by clicking them in the list — plus every limit with its reset time, today's token totals on this PC, the open Claude Code sessions, and the agents of the selected session (main agent and subagents, running or not).
- **Feed** (click an agent): that agent's latest prompts, replies, tool calls and results, updated live.

<p align="center">
  <img src="docs/card.png" width="340" alt="The Cbubble card: usage limits, today's tokens, sessions and agents">
  &nbsp;&nbsp;
  <img src="docs/feed.png" width="340" alt="An agent's feed: its latest prompts, replies, tool calls and results">
</p>
<p align="center">
  <em>Left: the card. Right: one agent's live feed. (Screenshots use fictitious data.)</em>
</p>

The widget shows while you're using Claude — a Claude Desktop window is open (minimising it keeps the widget), or a Claude Code session is running in a terminal. Close Claude, or send it to the tray, and the widget leaves the taskbar; nothing is read or sent until it is back. Cbubble itself keeps running in the background (a tray icon) and waits. The percentage turns green while a session is working. A dark theme makes the widget readable on a light taskbar.

## Download

**[⬇ Download Cbubble.msi](https://github.com/ChedyBM/Cbubble/releases/latest/download/Cbubble.msi)** — the latest installer, or see [all releases](https://github.com/ChedyBM/Cbubble/releases/latest).

Run the `.msi` and follow the wizard: it installs per-user (no admin), adds a Start-menu entry, and starts Cbubble with Windows. Windows SmartScreen may warn because the installer is not code-signed — choose **More info → Run anyway**.

Once installed, Cbubble checks GitHub for new versions and offers a one-click update — from a banner in the card or a tray notification; it installs the new `.msi` in place and relaunches.

See the [changelog](CHANGELOG.md) for what changed in each version.

## Run

```powershell
dotnet run -c Release
```

Or build once and start `bin\Release\net8.0-windows\Cbubble.exe`. A tray icon (right-click) opens the card or quits Cbubble; "Start with Windows" and "Quit" are also at the bottom of the card.

Flags for testing: `--offline` (no usage call), `--open` (card open at start), `--feed` (card and first agent's feed open).

## Where the data comes from

| Data | Source |
|---|---|
| Usage limits | A sign-in token, then the usage endpoints below. The terminal CLI token (`~/.claude/.credentials.json`) is used while valid; when it is missing or expired, the Claude Desktop app's own token is read from its OSCrypt store (`config.json` + `Local State`, AES-GCM key unwrapped with DPAPI) so the figures show with no terminal session. The token is read-only and sent only to `api.anthropic.com`. Figures come from `api/oauth/usage` (per-model limits) and, between calls, the `anthropic-ratelimit-*` reply headers of a one-token Messages request. |
| Sessions | `~/.claude/sessions/*.json` |
| Agents and feeds | `~/.claude/projects/<project>/<session>.jsonl` and `<session>/subagents/agent-*.jsonl` (+ `.meta.json`) |
| Today's tokens | `usage` blocks of every transcript written today |

Everything is read-only.

## Layout

- `BarWindow` — the taskbar widget, gauge or two-row strip (topmost, never takes focus, repositioned next to `TrayNotifyWnd`)
- `DetailsWindow` — the card
- `FeedWindow` — an agent's feed
- `Services/UsageService.cs` — usage limits
- `Services/SessionService.cs` — sessions, agents, feeds, token totals

Requires the .NET 8 Desktop Runtime.
