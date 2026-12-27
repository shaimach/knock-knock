# Knock Knock

**Documentation & interactive preview:** [knockknock.machnes.org](https://knockknock.machnes.org)

A lightweight, always-on-top, pulsing Windows alert window for AI agents and background tools that need your attention.

Knock Knock separates **alert presentation** from **app-specific detection**:
- **`KnockKnock.exe`** runs in the Windows system tray, watches `%LOCALAPPDATA%\KnockKnock\alerts\`, and displays a single bold, non-activating, pulsing orange-to-yellow window whenever one or more alerts are active.
- **Any app, hook, watcher, or script** can add, update, or clear alerts by calling `KnockKnock.exe set` / `clear` (or writing atomic JSON files directly to the alerts folder).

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
| `ownerPid` | No | PID of a background watcher process. If that process exits or crashes, Knock Knock automatically prunes the alert. |
| `ttlSeconds` | No | Optional expiration time in seconds from `updatedAtUtc`. `0` means no expiry. |
| `priority` | No | Higher priority rows appear first; ties are ordered oldest-first for click stability. |

### Integrating Codex (`knock-knock-for-codex`)

See [docs/CODEX_INTEGRATION.md](docs/CODEX_INTEGRATION.md) for a complete specification you can hand to Codex to update `knock-knock-for-codex` to push into Knock Knock.

### Integrating Antigravity

A ready-to-use Antigravity hook integration is included in [integrations/antigravity/](integrations/antigravity/README.md). Install it with:

```powershell
.\integrations\antigravity\build.ps1
.\integrations\antigravity\install.ps1
```

This installs `KnockKnockAntigravityHook.exe` alongside `KnockKnock.exe` and wires up global hooks in `%USERPROFILE%\.gemini\config\hooks.json` for finished turns (`Stop`, auto-clearing on focus) and `ask_question` prompts (`PreToolUse`/`PostToolUse`).

## Build and test

Run in PowerShell on 64-bit Windows with .NET Framework 4.x (no external SDK required). Exit any running `KnockKnock.exe` before rebuilding.

```powershell
# Build KnockKnock.exe
.\build.ps1

# Run unit tests
.\build.ps1 -Test

# Run unit + live indicator window tests
.\build.ps1 -WindowTest

# Run full live daemon + CLI end-to-end test
.\tests\Run-E2E.ps1
```

## License

Licensed under the [Apache License 2.0](LICENSE).
