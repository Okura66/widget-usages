# Usage Widget

<img src="Assets/AppIcon.png" alt="Usage Widget mascot" width="96">

A small, always-on-top Windows 11 widget for monitoring Codex, Claude Code, and Mistral API usage limits at a glance.

![Usage Widget screenshot](artifacts/widget-preview.png)

## Highlights

- Native WPF interface with a compact Windows 11-inspired design
- English interface by default, with French and Spanish translations
- Codex rolling and weekly usage limits
- Claude Code five-hour and weekly usage limits
- Mistral API monthly spending through a local Mistral web session
- Model-scoped Claude limits such as Fable, Opus, or Sonnet when Claude Code exposes them
- Optional display of Claude model-specific quota rows
- Five built-in themes with live switching from Settings
- Local reset countdowns and automatic refresh every five minutes
- Draggable from any non-interactive area
- Settings panel for provider visibility, model quotas, language, themes, Windows startup, and always-on-top mode
- Saved window position and preferences
- No telemetry; Claude credentials are read only in memory and never copied or logged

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
- `UsageWidget-win-x64.zip` contains the complete ready-to-run build and is the recommended download.

Extract the ZIP and run `UsageWidget.exe`. Windows SmartScreen may warn about the unsigned executable; review the source or build it locally if you prefer.

## How it works

### Codex

The widget starts the local `codex app-server --stdio`, completes its JSON-RPC handshake, and calls `account/rateLimits/read`. The app server reuses the account currently authenticated in the Codex CLI. The widget never reads or copies Codex credentials.

Changing the active account with `codex logout` and `codex login` also changes the account shown by the widget after the next refresh.

### Claude Code

The widget reads the OAuth access token managed by Claude Code in `~/.claude/.credentials.json` and polls Anthropic's usage endpoint every five minutes. The response provides the current five-hour and seven-day utilization and their reset timestamps, so the widget stays accurate after a reset and does not depend on an active terminal session.

The token is kept in memory only for the request. It is never copied to the widget settings, quota cache, logs, or any third-party service. If Claude Code's token has expired, the widget can invoke the local Claude CLI once to let it refresh its own credentials before retrying. The direct endpoint is not part of Anthropic's documented public API and may change; the implementation follows the approach used by [Claude Code Usage Monitor](https://github.com/CodeZeno/Claude-Code-Usage-Monitor/tree/main/src/poller).

### Mistral API

Open Settings, choose **Connect Mistral account**, and sign in on Mistral's own page inside the embedded WebView2 browser. The browser uses a dedicated persistent profile under the current user's local application data. The widget does not read or store the account password.

Every five minutes, the widget reuses that browser session to request the current UTC month's billing data from `GET https://admin.mistral.ai/api/billing/v2/usage`. It computes API spend locally from the response's usage units and pricing table. This is a private Mistral Admin Panel endpoint and may change without notice.

A regular inference key stored in `MISTRAL_API_KEY` remains useful for calling models but cannot read this billing data. No Enterprise Admin API key is required for the WebView2 flow.

The last successful Codex, Claude, and Mistral quota snapshots are cached locally. If a provider cannot be refreshed, its existing data remains visible and the footer identifies it as unsynchronized. Expired quota windows are removed rather than presented as current data.

Anthropic consistently exposes the five-hour and seven-day totals. Model-scoped limits, including Fable, are displayed automatically when the direct endpoint provides them, but some accounts omit these fields even when another Claude interface shows them.

Model-specific rows can be enabled or disabled in Settings. They appear only when Anthropic returns a dedicated model bucket or scope; the widget does not invent a per-model split from the aggregate weekly percentage.

## Requirements

- Windows 11 x64
- Codex CLI installed and signed in for Codex usage data
- Claude Code signed in to a compatible subscription for Claude usage data
- Microsoft Edge WebView2 Runtime and a Mistral account for monthly spending data (optional)

## Settings and translations

Open the gear menu to:

- switch between English, French, and Spanish;
- switch between Graphite Aurora, Midnight Blue, Warm Ember, Frost Light, and Violet Noir;
- show or hide the Codex, Claude Code, and Mistral API cards;
- show or hide Claude's model-specific quota rows;
- toggle always-on-top mode;
- start the widget automatically when the current user signs in to Windows.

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
- Codex authentication remains inside the local Codex app server.
- Claude's OAuth token is read from the credential file managed by Claude Code, used only in memory, and never copied, cached, or logged.
- Claude usage polling connects directly to `api.anthropic.com`; no token or usage data is sent to a project-owned backend or third party.
- Mistral spending polling connects directly to `admin.mistral.ai`; its isolated WebView2 profile and session cookies remain in the current user's local application data.
- Only the last successful quota percentages or spending amounts, limits, reset timestamps, plan label, currency, and update time are cached locally for offline display.

## Limitations

- Claude's direct usage endpoint is undocumented and may change without notice; the widget marks Claude as unsynchronized while retaining its last valid snapshot.
- Claude model-specific limits depend on fields supplied by the installed Claude Code version.
- Mistral's web billing endpoint is private and can change; an expired session requires signing in again from Settings.
- The binaries in GitHub Releases are unsigned.

## Contributing

Bug reports and pull requests are welcome. See [CONTRIBUTING.md](CONTRIBUTING.md) before submitting changes.

## License and trademarks

The source code is available under the [MIT License](LICENSE).

Codex, OpenAI, Claude, Anthropic, Mistral, and their respective marks belong to their owners. This personal project is not affiliated with or endorsed by OpenAI, Anthropic, or Mistral AI. The UI uses an original terminal symbol for Codex and the Anthropic monogram for Claude Code.
