# Knock Knock Remote Bridge

The **Remote Bridge** lets any remote Linux, macOS, or WSL host (over SSH `RemoteForward` or Tailscale) push and clear Knock Knock alerts on your Windows desktop using the exact same alert schema as local tools.

## How it works

1. **On Windows:** `KnockKnock.exe` optionally runs an embedded, loopback-only HTTP/1.1 listener (`127.0.0.1:47621` by default) protected by a 256-bit Bearer token stored in `%LOCALAPPDATA%\KnockKnock\bridge.json`. Because it uses `TcpListener` on loopback, it requires **no Administrator privileges** and **no Windows Firewall changes**.
2. **Over SSH (recommended):** Add one `RemoteForward` line in your Windows `~/.ssh/config`. Every SSH session (including Remote-SSH IDE sessions) automatically forwards `127.0.0.1:47621` on the remote host to `127.0.0.1:47621` on your laptop — encrypted inside your SSH tunnel, with zero network exposure and `<1 ms` fast-fail when disconnected.
3. **On the remote host:** Any tool, build script, cron job, or agent integration calls `knockknock-remote` (zero-dependency Python 3 stdlib CLI) or sends plain HTTP requests with `Authorization: Bearer <token>`.

## Setup

### 1. Enable the bridge on Windows

```powershell
# Generate a random token and write %LOCALAPPDATA%\KnockKnock\bridge.json
KnockKnock.exe bridge init

# Restart KnockKnock.exe (exit from tray icon, then relaunch)
# Confirm config:
KnockKnock.exe bridge status

# Print the bearer token so you can copy it to your remote host
KnockKnock.exe bridge token
```

### 2. Forward the loopback port in Windows `~/.ssh/config`

```sshconfig
Host my-vps
    HostName 100.100.179.19
    User shai
    RemoteForward 127.0.0.1:47621 127.0.0.1:47621
```

*(Ensure `AllowTcpForwarding yes` is enabled on the remote SSH server.)*

### 3. Install `knockknock-remote` and store the token on the remote host

```bash
install -d -m 0700 ~/.config/knockknock
# Paste the token from `KnockKnock.exe bridge token`:
umask 077 && cat > ~/.config/knockknock/bridge-token

install -m 0755 bridge/knockknock-remote ~/.local/bin/knockknock-remote
```

### 4. Test it

```bash
knockknock-remote health
knockknock-remote set \
  --id test-remote \
  --source shell \
  --title "Remote build finished" \
  --detail "All tests passed (my-vps)" \
  --action "Open Terminal" \
  --process "WindowsTerminal" \
  --clear-on-click

knockknock-remote clear --id test-remote
```

## HTTP API Reference

All `/alerts` endpoints require `Authorization: Bearer <token>`. Request bodies are capped at 64 KiB.

| Method & Path | Purpose |
|---|---|
| `GET /health` | Liveness check (`{"status":"ok","version":"1.1.0"}`). No auth required. |
| `GET /alerts` | List active alerts as JSON (`?includeDeferred=1` includes pending `delayMs`/`notBeforeUtc` alerts). |
| `PUT /alerts/<id>` or `POST /alerts` | Create or update an alert using the standard Knock Knock alert JSON schema (supports `delayMs` / `notBeforeUtc`). |
| `DELETE /alerts/<id>` | Clear a single alert by ID (also cancels a pending deferred alert before it appears). |
| `DELETE /alerts?source=<name>` | Clear all alerts from one source. |
| `DELETE /alerts` | Clear all alerts. |

## Optional: Tailscale / non-SSH transport

If you want alerts from detached background/cron tasks when no SSH session is open, you can bind the bridge to your Windows laptop's Tailscale IP (`KnockKnock.exe bridge init --bind 100.x.y.z --port 47621`), allow TCP `47621` from your Tailscale interface in Windows Firewall, and set `KNOCK_KNOCK_BRIDGE_URL=http://100.x.y.z:47621` in `~/.config/knockknock/bridge.env` on the remote host.
