# Changelog

All notable changes to Cbubble are documented here.

## [0.3.1] - 2026-12-24

### Fixed
- Hide the widget while a fullscreen app is in front (a game, or a video in fullscreen),
  instead of sitting on top of it.
- The gauge no longer drifts to the right of the tray (the window kept the two-row strip's width).

## [0.3.0] - 2026-12-17

### Added
- Light and dark themes for the taskbar widget and for the card, chosen with a day/night
  selector in the settings menu (the gear, top-right of the card). Dark widget marks make
  the widget readable on a light taskbar.
- A language selector (English / French) in the settings menu: the whole interface switches
  live and the choice is remembered.

### Changed
- The agent-feed separator before each prompt is now a full-width accent line.

### Fixed
- The settings menu now closes when you click outside it, like the card.

## [0.2.2] - 2026-12-16

### Added
- A separator in the agent feed before each new prompt, so successive exchanges are easy to tell apart.

### Fixed
- The widget-style menu now stays open after picking a style, so styles can be compared.
- The agent feed no longer jumps back to the bottom on every update when you have scrolled up to read; it only follows new activity if you are already at the bottom.

## [0.2.1] - 2026-12-16

### Changed
- Larger widget-style menu, with a "Style du widget" label beside the two style icons.

## [0.2.0] - 2026-12-16

### Added
- Two taskbar widget styles, switchable from a gear menu in the card: the round gauge
  (one metric) or the two-row strip (two metrics). Pick which limits appear by clicking
  them in the card's list; the widget updates live and remembers the choice.

## [0.1.7] - 2026-12-16

### Added
- Auto-update: Cbubble checks the project's GitHub releases and, when a newer version is
  available, offers a one-click install — a tray balloon and a banner in the card. It
  downloads the MSI and upgrades in place (per-user, no admin), then relaunches.

## [0.1.6] - 2026-12-16

### Changed
- Refresh the usage figures about once a minute while a Claude Code session is still
  running, instead of only when a turn ends — a long session now updates as it goes
  (still at most one call per minute, usage service still limited to once every 5 min).

## [0.1.5] - 2026-12-16

### Added
- Show the taskbar percentage in green while a Claude Code session is working.

### Changed
- Keep the gauge on the taskbar when the Claude Desktop window is minimised; it now
  leaves only when Claude is closed or sent to the tray.

## [0.1.4] - 2026-12-16

### Changed
- Smaller gauge, tucked closer to the system tray (less empty space).

## [0.1.3] - 2026-12-16

### Added
- Pick which limit the gauge shows from the card (5-hour, weekly all-models, or a
  model's weekly limit); the choice is remembered across runs.

### Changed
- Replace the two-row taskbar strip with a round gauge: one limit, a single percentage
  in the middle, a colour-changing ring (green → amber → red).

## [0.1.2] - 2026-12-16

### Added
- Application and tray icon (coral sunburst).
- Per-user MSI installer (WiX): Start-menu entry, start with Windows, no admin.

### Changed
- Show the widget while a Claude Desktop window is open **or** a Claude Code terminal
  session is running; ignore leftover background processes.

### Fixed
- Close the card on a second click of the widget.

## [0.1.0] - 2026-12-16

### Added
- First version: Claude Code usage in the Windows taskbar — a strip with the 5-hour and
  weekly limits, a card (every limit, today's tokens, sessions, agents) and a live
  per-agent feed. Read-only; works while the Claude Desktop app is running.
