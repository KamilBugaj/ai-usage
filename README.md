# KB.AI.Usage - AI usage & rate-limit tracker for Claude, ChatGPT and Copilot

A system-tray app that tracks your AI tool usage locally. No telemetry, no cloud.
Monitors rate limits and quotas for **Claude.ai**, **ChatGPT**, and **GitHub Copilot**:
connect each from inside the app, no manual token pasting.

![AI Usage app window showing Claude.ai and usage tiles](./docs/screenshots/app-preview.png)

## Download

Go to [Releases](https://github.com/KamilBugaj/ai-usage-app-releases/releases/latest)
and grab the file for your platform:

| Platform      | File                                | Notes                  |
|---------------|-------------------------------------|------------------------|
| Windows       | `KB.AI.Usage-Setup.exe`             | Installer              |
| macOS (M1+)   | `KB.AI.Usage-osx-arm64.zip`         | Apple Silicon          |
| macOS (Intel) | `KB.AI.Usage-osx-x64.zip`           | Intel                  |

## Installation

### Windows

Run `KB.AI.Usage-Setup.exe`.

SmartScreen may block it (the app is not code-signed):
click **More info** → **Run anyway**.

### macOS

Unzip the archive. Before first launch, remove the quarantine flag (Gatekeeper
blocks unsigned apps):

```bash
xattr -dr com.apple.quarantine KB.AI.Usage.app
```

Alternatively: right-click the `.app` → Open → Open.

## First launch

The app appears in the system tray. Click the tray icon (or choose **Status** from the tray menu) to see the dashboard,
then the **⚙ gear** to open Settings.

> Tip (Windows): if the tray icon hides in the overflow (⌃) flyout, drag it onto the
> taskbar, or enable it under Settings → Personalization → Taskbar → *Other system tray icons*.

### Connecting providers

Everything is done from the in-app **Settings** panel: no config files, no DevTools,
no token pasting. Each provider has a **Connect** button (and **Disconnect** to revoke):

- **Claude.ai**: Connect opens a login window; sign in once and the app reuses the
  session to read your 5h + weekly limits. Tick **Show usage credits** to also see the
  credits you purchased on the tile, plus any bonus credits from Anthropic while you have
  some (off by default).
- **ChatGPT**: Connect opens a login window. The tile shows the limit your plan reports:
  the 5h window on Plus / Pro, the monthly window on a free account, or the monthly
  credit allowance on a Business seat. If the account reports none, the tile says so.
- **GitHub Copilot**: Connect starts a GitHub **device-flow** sign-in: your browser
  opens with a code to authorize. After that the tile shows your AI Credits usage
  (premium requests on legacy annual plans).

### Customising the dashboard

In Settings you can also pick a **theme** (Mocha / Latte / Nord) and accent colour,
**enable/disable** tiles, **drag to reorder** them, switch each tile between **small/large**,
and set an **alert threshold** (default 80%) that highlights a tile when usage gets close.

**Ultra compact** (Settings → Appearance) shrinks the dashboard to a chrome-less mini
strip: no header, minimal one-line tiles, and the details (reset times, status) move to
hover tooltips:

![Ultra compact dashboard](./docs/screenshots/ultra-compact.png)

In this mode a click anywhere on the window hides it back to the tray; reopen it from the
tray icon and reach Settings from the tray menu, as usual.

Config is stored at `%APPDATA%\AiUsage\config.json` (Windows) or
`~/.config/AiUsage/config.json` (macOS/Linux), but you normally never need to touch it.

## Building from source

See [docs/build-from-source.md](./docs/build-from-source.md). In short: .NET 10 SDK, then:

```bash
dotnet build KB.AI.Usage.slnx -c Release
dotnet test KB.AI.Usage.slnx
```

Architecture overview: [ARCHITECTURE.md](./ARCHITECTURE.md).

## Reporting issues

Open an [issue](../../issues) in this repo.

## License

[MIT](./LICENSE) © Kamil Bugaj

Bundled third-party components (Avalonia, CommunityToolkit.Mvvm, the Inter font,
Microsoft Edge WebView2) are attributed in [THIRD-PARTY-NOTICES.txt](./THIRD-PARTY-NOTICES.txt).
