# Cbubble

Claude Code usage in the Windows taskbar.

<p align="center">
  <img src="docs/strip.png" width="420" alt="The Cbubble strip in the taskbar: 5h 42% and weekly 61%"><br>
  <em>A small strip sits left of the tray and shows your Claude usage.</em>
</p>

- **Strip** (left of the tray): the 5-hour and 7-day limits as two segmented bars with percentage and time to reset.
- **Card** (click the strip): every limit with its reset time, today's token totals on this PC, the open Claude Code sessions, and the agents of the selected session (main agent and subagents, running or not).
- **Feed** (click an agent): that agent's latest prompts, replies, tool calls and results, updated live.

<p align="center">
  <img src="docs/card.png" width="360" alt="The Cbubble card: usage limits, today's tokens, sessions and agents">
  &nbsp;&nbsp;
  <img src="docs/feed.png" width="360" alt="An agent's feed: its latest prompts, replies, tool calls and results">
</p>
<p align="center">
  <em>Left: the card. Right: one agent's live feed. (Screenshots use fictitious data.)</em>
</p>

The widget only works while the Claude Desktop app is running. When it isn't, the strip leaves the taskbar and nothing is read or sent; it comes back within a few seconds of the app starting. Cbubble itself stays in the background to watch for it.

## Download

**[⬇ Download Cbubble.msi](https://github.com/ChedyBM/Cbubble/releases/latest/download/Cbubble.msi)** — the latest installer, or see [all releases](https://github.com/ChedyBM/Cbubble/releases/latest).

Run the `.msi` and follow the wizard: it installs per-user (no admin), adds a Start-menu entry, and starts Cbubble with Windows. Windows SmartScreen may warn because the installer is not code-signed — choose **More info → Run anyway**.

## Run

```powershell
dotnet run -c Release
```

Or build once and start `bin\Release\net8.0-windows\Cbubble.exe`. "Start with Windows" and "Quit" are at the bottom of the card.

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

- `BarWindow` — the taskbar strip (topmost, never takes focus, repositioned next to `TrayNotifyWnd`)
- `DetailsWindow` — the card
- `FeedWindow` — an agent's feed
- `Services/UsageService.cs` — usage limits
- `Services/SessionService.cs` — sessions, agents, feeds, token totals

Requires the .NET 8 Desktop Runtime.
