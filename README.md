# Knock Knock

**Documentation & interactive preview:** [knockknock.machnes.org](https://knockknock.machnes.org)

A lightweight, always-on-top, pulsing Windows alert window for AI agents and background tools that need your attention.

Knock Knock separates **alert presentation** from **app-specific detection**:
- **`KnockKnock.exe`** runs in the Windows system tray, watches `%LOCALAPPDATA%\KnockKnock\alerts\`, optionally runs an authenticated loopback HTTP bridge (`127.0.0.1:47621`), and displays a single bold, non-activating, pulsing orange-to-yellow window whenever one or more alerts are active.
- **Any local or remote app, hook, watcher, or script** can add, update, defer (`delayMs`), or clear alerts by calling `KnockKnock.exe set` / `clear`, writing atomic JSON files directly, or sending alerts over SSH `RemoteForward` / Tailscale via [bridge/knockknock-remote](bridge/README.md).

Clicking an alert row brings its target app forward without stealing focus when the window appears. Clicking the `×` button on any row dismisses that alert immediately.

## Start automatically on Windows

1. Copy `KnockKnock.exe` into `%LOCALAPPDATA%\Programs\Knock Knock`.
2. Press **Win + R**, enter `shell:startup`, and create a shortcut named **Knock Knock** pointing to `%LOCALAPPDATA%\Programs\Knock Knock\KnockKnock.exe`.
3. Double-click the shortcut to start it now. The orange door-knocker icon beside the clock shows that Knock Knock is watching.

To quit, right-click the tray icon and choose **Exit Knock Knock**.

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
