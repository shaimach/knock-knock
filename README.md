# Knock Knock

**One-prompt AI install & interactive preview:** [knockknock.machnes.org](https://knockknock.machnes.org/#install)

**Knock Knock** is a lightweight Windows system-tray utility that makes sure you never miss an AI agent or background tool waiting on your input. Whenever one or more tools need your attention—an approval prompt, a question, an error, or a finished turn—Knock Knock shows a single bold, always-on-top, pulsing orange-to-yellow alert window on your active monitor **without stealing keyboard focus** while you keep typing in another app.

- **Unobtrusive when quiet, impossible to miss when needed:** While nothing needs you, Knock Knock stays completely hidden in the system tray. As soon as an alert arrives, the pulsing window appears on top of every window (even full-screen browsers or editors) without interrupting your cursor or active window.
- **One click to jump straight in:** Clicking an alert row activates and brings its target window forward (for example, Codex Desktop, Antigravity, or Windows Terminal). Clicking the `×` button on any row dismisses that alert immediately.
- **Self-healing alerts:** Alerts automatically clean themselves up when resolved, when you switch back to an informational app (`clearOnFocus`), if a background watcher crashes (`ownerPid`), or silently before ever appearing if a short grace delay (`delayMs`) is cleared in time.
- **Decoupled architecture:** Knock Knock separates **alert presentation** from **app-specific detection**:
  - **`KnockKnock.exe`** runs in the Windows system tray, watches `%LOCALAPPDATA%\KnockKnock\alerts\`, and optionally runs an authenticated loopback HTTP bridge (`127.0.0.1:47621`) so remote Linux/macOS SSH sessions can alert your Windows laptop with no firewall changes.
  - **Any local or remote app, hook, watcher, or script** can add, update, defer (`delayMs`), or clear alerts via `KnockKnock.exe set` / `clear`, atomic JSON files, or [bridge/knockknock-remote](bridge/README.md).

## Manual installation

> **Using Codex or Antigravity?** Paste the ready-made install prompt from [knockknock.machnes.org/#install](https://knockknock.machnes.org/#install) and let your AI handle the steps below automatically.

Knock Knock itself is a single zero-dependency Windows executable (`KnockKnock.exe`, compiled against built-in .NET Framework 4.x). Once running in the system tray, it watches `%LOCALAPPDATA%\KnockKnock\alerts\` and displays the pulsing alert window whenever any connected tool (such as Codex, Antigravity, a remote SSH session, or your own script) publishes an alert.

1. Download [`KnockKnock.exe`](https://github.com/shaimach/knock-knock/raw/main/KnockKnock.exe) (or build it from source with `.\build.ps1`) and place it in `%LOCALAPPDATA%\Programs\Knock Knock\KnockKnock.exe`.
2. Press **Win + R**, enter `shell:startup`, and create a shortcut named **Knock Knock** pointing to `%LOCALAPPDATA%\Programs\Knock Knock\KnockKnock.exe`.
3. Double-click the shortcut to start it now. The orange door-knocker icon beside the clock shows that Knock Knock is watching.
4. Connect your tools—see [Codex](#integrating-codex-knock-knock-for-codex), [Antigravity](#integrating-antigravity-knock-knock-for-antigravity), [Remote Bridge](#remote-bridge-linux--macos--ssh--tailscale), or the [CLI commands](#cli-commands) below.

To quit, right-click the tray icon and choose **Exit Knock Knock**. To update, exit it from the tray menu, replace `KnockKnock.exe`, and launch the shortcut again.

## Connecting apps to Knock Knock

Every producer—whether a push hook or a background pull watcher—uses the same simple interface.

### CLI commands

```powershell
# Add or update an alert
KnockKnock.exe set `
  --id codex `
  --source codex `
  --title "Codex needs your permission" `
  --detail "2 approvals pending" `
  --action "Open Codex" `
  --package-family "OpenAI.Codex_2p2nqsd0c76g0" `
  --aumid "OpenAI.Codex_2p2nqsd0c76g0!App" `
  --process "ChatGPT,Codex" `
  --owner-pid 12345 `
  --priority 10

# Clear a single alert
KnockKnock.exe clear --id codex

# Clear all alerts from one source
KnockKnock.exe clear --source codex

# Clear everything
KnockKnock.exe clear --all

# Inspect active alerts as JSON
KnockKnock.exe list
```

You can also pipe a JSON alert object via `--stdin-json`:

```powershell
'{"id":"demo","title":"Build finished","detail":"Tests passed","clearOnClick":true}' | KnockKnock.exe set --stdin-json
```

### Direct JSON file protocol

Alerts are stored as individual UTF-8 JSON files in `%LOCALAPPDATA%\KnockKnock\alerts\<id>.json` (override with `KNOCK_KNOCK_ALERTS_DIR` or `--dir <path>`).

```json
{
  "id": "codex",
  "source": "codex",
  "title": "Codex needs your permission",
  "detail": "2 approvals pending",
  "actionLabel": "Open Codex",
  "activate": {
    "packageFamily": "OpenAI.Codex_2p2nqsd0c76g0",
    "aumid": "OpenAI.Codex_2p2nqsd0c76g0!App",
    "processNames": ["ChatGPT", "Codex"],
    "windowTitleContains": "",
    "hwnd": 0
  },
  "clearOnFocus": false,
  "clearOnClick": false,
  "ownerPid": 12345,
  "ttlSeconds": 0,
  "priority": 10,
  "updatedAtUtc": "2026-12-27T21:00:00Z"
}
```

#### Field reference

| Field | Required | Description |
|---|---|---|
| `id` | Yes | Unique alert ID (`1–128` chars of `[A-Za-z0-9._-]`). Maps to `<id>.json`. |
| `title` | Yes | Primary bold heading shown on the alert row. |
| `source` | No | Producer name (e.g. `codex`, `antigravity`), used for `clear --source <name>`. |
| `detail` | No | Secondary status text (e.g. `2 approvals pending`). |
| `actionLabel` | No | Call-to-action appended to `detail` (e.g. `Open Codex`). |
| `activate` | No | Safe target descriptor used to focus the app on click (`hwnd`, `packageFamily`, `processNames`, `windowTitleContains`, `aumid`). |
| `clearOnFocus` | No | If `true`, Knock Knock automatically clears the alert as soon as the target app becomes the foreground window. |
| `clearOnClick` | No | If `true`, clicking the alert row clears it after activating the target app. |
| `ownerPid` | No | PID of a local background watcher process. If that process exits or crashes, Knock Knock automatically prunes the alert. |
| `ttlSeconds` | No | Optional expiration time in seconds from `updatedAtUtc`. `0` means no expiry. |
| `delayMs` | No | Optional grace delay in milliseconds before showing the alert. Converted to `notBeforeUtc` on write; clearing the alert before `notBeforeUtc` cancels it silently before it ever appears. |
| `notBeforeUtc` | No | Optional ISO-8601 UTC timestamp before which the alert remains hidden (useful for stateless debouncing of fast auto-approved commands). |
| `priority` | No | Higher priority rows appear first; ties are ordered oldest-first for click stability. |

### Remote Bridge (Linux / macOS / SSH / Tailscale)

Knock Knock includes an opt-in, loopback-only HTTP/1.1 bridge (`127.0.0.1:47621` with a 256-bit Bearer token — no Admin rights or Windows Firewall rules needed when forwarded over SSH) plus a zero-dependency remote CLI ([bridge/knockknock-remote](bridge/knockknock-remote)).

1. On Windows: `KnockKnock.exe bridge init` (then restart Knock Knock and run `KnockKnock.exe bridge token`).
2. In Windows `~/.ssh/config` for your remote host: `RemoteForward 127.0.0.1:47621 127.0.0.1:47621`.
3. On the remote host: store the token in `~/.config/knockknock/bridge-token` (`chmod 0600`) and run `knockknock-remote set --id build --title "Build finished"`.

See [bridge/README.md](bridge/README.md) for the full HTTP API and Tailscale setup.

### Integrating Codex (`knock-knock-for-codex`)

For background approval alerts, install the Windows watcher, enable Codex host debug logging, and fully restart ChatGPT Desktop. Verify the integration with a real approval while your browser has focus. [Codex watcher installation instructions](https://github.com/shaimach/knock-knock-for-codex#manual-installation)

See [docs/CODEX_INTEGRATION.md](docs/CODEX_INTEGRATION.md) for the specification for [knock-knock-for-codex](https://github.com/shaimach/knock-knock-for-codex).

### Integrating Antigravity (`knock-knock-for-antigravity`)

Antigravity integration lives in its dedicated companion repository, **[knock-knock-for-antigravity](https://github.com/shaimach/knock-knock-for-antigravity)**, which supports:
- Both **local Windows** sessions (direct JSON writes) and **remote Linux/SSH** sessions (via the Knock Knock Remote Bridge).
- Exact alerts for finished turns (`Stop`), errors, and `ask_question` prompts.
- Configurable **permission-prompt heuristics** (`BypassSandbox`, `ask` grants, shell constructs, outside-workspace file ops) using `delayMs` stateless debouncing so fast auto-approved tool calls never flash.

*(A legacy Windows-only hook helper remains in [integrations/antigravity/](integrations/antigravity/README.md) for reference.)*

## Build and test

Run in PowerShell on 64-bit Windows with .NET Framework 4.x (no external SDK required). Exit any running `KnockKnock.exe` before rebuilding.

```powershell
# Build KnockKnock.exe
.\build.ps1

# Run unit tests
.\build.ps1 -Test

# Run unit + live indicator window tests
.\build.ps1 -WindowTest

# Run full live daemon + CLI + bridge end-to-end test
.\tests\Run-E2E.ps1

# Run Python unit tests for the remote bridge CLI (Linux/macOS/Windows)
python3 -m unittest -v tests/test_bridge_client.py
```

## License

Licensed under the [Apache License 2.0](LICENSE).
