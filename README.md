# Usage Widget

A small, always-on-top Windows 11 widget for monitoring Codex and Claude Code usage limits at a glance.

![Usage Widget screenshot](artifacts/widget-preview.png)

## Highlights

- Native WPF interface with a compact Windows 11-inspired design
- English interface by default, with French and Spanish translations
- Codex rolling and weekly usage limits
- Claude Code five-hour and weekly usage limits
- Model-scoped Claude limits such as Fable, Opus, or Sonnet when Claude Code exposes them
- Five built-in themes with live switching from Settings
- Local reset countdowns and automatic refresh every five minutes
- Draggable from any non-interactive area
- Settings panel for provider visibility, language, Windows startup, Claude setup, and always-on-top mode
- Saved window position and preferences
- No telemetry and no direct access to OAuth token files

## Themes

Choose a theme from **Settings → Theme**. The selection is applied immediately and saved locally.

| Graphite Aurora | Midnight Blue |
| --- | --- |
| ![Graphite Aurora theme](artifacts/theme-previews/graphite.png) | ![Midnight Blue theme](artifacts/theme-previews/midnight.png) |

| Warm Ember | Frost Light |
| --- | --- |
| ![Warm Ember theme](artifacts/theme-previews/ember.png) | ![Frost Light theme](artifacts/theme-previews/frost.png) |

| Violet Noir |
| --- |
| ![Violet Noir theme](artifacts/theme-previews/violet.png) |

## Download

Download the latest Windows build from [GitHub Releases](https://github.com/Okura66/widget-usages/releases/latest).

- `UsageWidget.exe` is the standalone application.
- `UsageWidget-win-x64.zip` also includes the Claude Code setup scripts and is the recommended download.

Extract the ZIP and run `UsageWidget.exe`. Windows SmartScreen may warn about the unsigned executable; review the source or build it locally if you prefer.

## How it works

### Codex

The widget starts the local `codex app-server --stdio`, completes its JSON-RPC handshake, and calls `account/rateLimits/read`. The app server reuses the account currently authenticated in the Codex CLI. The widget never reads or copies Codex credentials.

Changing the active account with `codex logout` and `codex login` also changes the account shown by the widget after the next refresh.

### Claude Code

Claude Code does not currently provide a supported standalone endpoint for querying individual Pro or Max plan limits. Instead, its official `statusLine` integration receives a `rate_limits` object after a session's first API response.

The included bridge stores only quota percentages, reset timestamps, active rejection states, and an update timestamp in:

```text
%LOCALAPPDATA%\UsageWidget\claude-usage.json
```

Open **Settings → Configure Claude Code** in the widget, or run:

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\Install-ClaudeBridge.ps1
```

The installer backs up `~/.claude/settings.json` before changing the `statusLine` command. Send at least one message in Claude Code afterward so the quota data reaches the local cache.

When Claude rejects a request because a limit was reached, the bridge marks the matching window as blocked and keeps the last percentage Claude reported. It also merges concurrent session snapshots so an older agent cannot overwrite newer usage for the same reset window.

Claude Code currently guarantees the five-hour and seven-day fields only. Model-scoped limits, including Fable, are displayed automatically when they are present in `rate_limits`, but some Claude Code versions and plans may omit them even when the Claude desktop UI shows them.

## Requirements

- Windows 11 x64
- Codex CLI installed and signed in for Codex usage data
- Claude Code signed in to a compatible subscription for Claude usage data

## Settings and translations

Open the gear menu to:

- switch between English, French, and Spanish;
- switch between Graphite Aurora, Midnight Blue, Warm Ember, Frost Light, and Violet Noir;
- show or hide the Codex and Claude Code cards;
- toggle always-on-top mode;
- start the widget automatically when the current user signs in to Windows;
- install the Claude Code status-line bridge.

The startup option writes a single `UsageWidget` value to `HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Run`. It requires no administrator privileges and is removed when the option is disabled.

English is the default. Preferences are stored locally in `%LOCALAPPDATA%\UsageWidget\settings.json`. Translation files live in [`Locales/`](Locales/) and share the same keys across all supported languages.

## Build from source

Install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0), then run:

```powershell
git clone https://github.com/Okura66/widget-usages.git
cd widget-usages
dotnet run
```

Create a self-contained release:

```powershell
.\scripts\Publish.ps1
```

The output is written to `publish\`.

## Privacy and security

- No telemetry is collected.
- No OAuth token or credential file is read by the widget.
- Codex authentication remains inside the local Codex app server.
- Claude data is supplied by the configured `statusLine` process and cached locally.
- The widget makes no direct calls to private or undocumented Claude endpoints.

## Limitations

- Claude data refreshes only when Claude Code invokes its status line, normally after activity in a session.
- Claude model-specific limits depend on fields supplied by the installed Claude Code version.
- The binaries in GitHub Releases are unsigned.

## Contributing

Bug reports and pull requests are welcome. See [CONTRIBUTING.md](CONTRIBUTING.md) before submitting changes.

## License and trademarks

The source code is available under the [MIT License](LICENSE).

Codex, OpenAI, Claude, Anthropic, and their respective marks belong to their owners. This personal project is not affiliated with or endorsed by OpenAI or Anthropic. The UI uses an original terminal symbol for Codex and the Anthropic monogram for Claude Code.
