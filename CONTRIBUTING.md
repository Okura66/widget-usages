# Contributing

Thanks for helping improve Usage Widget.

## Development setup

1. Install Windows 11 and the .NET 10 SDK.
2. Clone the repository.
3. Run `dotnet restore`.
4. Start the app with `dotnet run`.

Codex and Claude Code are optional while working on the interface. Missing providers should remain a supported UI state.

## Pull requests

- Keep changes focused and explain the user-facing behavior.
- Preserve the local-only credential model: do not read OAuth token files or call undocumented account endpoints.
- Never commit generated build output, local caches, credentials, or account-specific data.
- Run `dotnet build -c Release` before opening a pull request.
- Include an updated screenshot when changing the interface materially.

## Reporting issues

Include the Windows version, Codex CLI version, Claude Code version, and the exact message displayed by the widget. Remove usernames, paths, account details, and tokens from logs or screenshots.
