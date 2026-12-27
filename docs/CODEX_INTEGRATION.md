# Handoff Guide: Updating `knock-knock-for-codex` to Use Knock Knock

This document specifies how to update **`knock-knock-for-codex`** so that it acts as a dedicated **Codex approval watcher** pushing alerts into the shared **`Knock Knock`** notice window instead of rendering its own flashing window.

---

## Goal

- Keep `knock-knock-for-codex`'s proven log-tailing and approval correlation logic (`ApprovalLog.cs` / `CodexDesktop.Processes`).
- Remove the duplicate pulsing UI window (`Indicator` in `PermissionAlert.cs`) — or optionally keep it only behind a `--standalone` flag if backward compatibility is desired.
- Whenever the pending Codex approval count changes, push the current state to **Knock Knock** so Codex approvals appear inside the unified pulsing window alongside alerts from other tools (such as Antigravity).

---

## Integration Contract

Knock Knock watches UTF-8 JSON files in:

```text
%LOCALAPPDATA%\KnockKnock\alerts\<id>.json
```

(Overridable via the `KNOCK_KNOCK_ALERTS_DIR` environment variable.)

You can integrate in **either** of two equivalent ways. **Option A (direct atomic file write)** is recommended for `knock-knock-for-codex` because it requires zero subprocess spawning and works even if `KnockKnock.exe` is installed in a custom location.

### Option A (Recommended): Write / Delete `codex.json` Directly

1. **Resolve the alerts directory:**
   ```csharp
   string dir = Environment.GetEnvironmentVariable("KNOCK_KNOCK_ALERTS_DIR");
   if (String.IsNullOrWhiteSpace(dir))
       dir = Path.Combine(
           Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
           "KnockKnock", "alerts");
   ```

2. **Alert file path:**
   Use a single stable ID: `codex` → `<alertsDir>\codex.json`.

3. **When `pendingCount > 0` (and `pendingCount` changed, or on first detection):**
   Write the following JSON atomically (write to `codex.json.<pid>.tmp` in the same directory, then replace `codex.json` via Win32 `MoveFileEx(..., MOVEFILE_REPLACE_EXISTING)`):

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
       "processNames": ["ChatGPT", "Codex"]
     },
     "clearOnFocus": false,
     "clearOnClick": false,
     "ownerPid": 12345,
     "priority": 10,
     "updatedAtUtc": "2026-12-27T21:00:00.0000000Z"
   }
   ```

   **Field rules for Codex:**
   - `detail`: `pendingCount == 1 ? "1 approval pending" : pendingCount + " approvals pending"`
   - `clearOnFocus`: **`false`** — Codex approvals must remain visible even if Codex is focused until the user actually approves, declines, or cancels.
   - `clearOnClick`: **`false`** — clicking the alert brings Codex forward, but does not resolve the approval.
   - `ownerPid`: `Process.GetCurrentProcess().Id` — if the Codex watcher exits or crashes unexpectedly, Knock Knock automatically detects the dead PID and clears `codex.json`.
   - `priority`: `10` (high priority so blocking permission prompts appear above informational messages).
   - `updatedAtUtc`: `DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture)`.

4. **When `pendingCount == 0` (and previously `> 0`, or on startup / graceful shutdown):**
   Delete `<alertsDir>\codex.json` if it exists (ignore `FileNotFoundException`).

5. **Respect manual dismissal by the user:**
   Knock Knock lets the user manually dismiss a stuck alert by clicking `×` (which deletes `codex.json`).
   - Only write `codex.json` when `pendingCount` **changes** (e.g., `0 → 1`, `1 → 2`, `2 → 1`), **not** on every 750 ms poll tick while the count is unchanged!
   - That way, if a Codex log record was missed and the user clicks `×` in Knock Knock to dismiss a stuck alert, the Codex watcher will **not** immediately resurrect it 750 ms later. (If a *new* approval later arrives and the count changes, it will naturally alert again.)

6. **On graceful exit (or when Codex exits):**
   Delete `codex.json` in `Dispose` / shutdown so the alert disappears immediately without waiting for `ownerPid` pruning.

---

### Option B: Invoke `KnockKnock.exe` CLI

If you prefer invoking the CLI instead of writing JSON directly:

**When `pendingCount > 0`:**
```powershell
KnockKnock.exe set `
  --id codex `
  --source codex `
  --title "Codex needs your permission" `
  --detail "2 approvals pending" `
  --action "Open Codex" `
  --package-family "OpenAI.Codex_2p2nqsd0c76g0" `
  --aumid "OpenAI.Codex_2p2nqsd0c76g0!App" `
  --process "ChatGPT,Codex" `
  --owner-pid <watcherPid> `
  --priority 10
```

**When `pendingCount == 0` or on exit:**
```powershell
KnockKnock.exe clear --id codex
```

`KnockKnock.exe` is compiled with `/target:winexe`, so invoking it via `Process.Start` never flashes a console window.

---

## Recommended Refactors in `knock-knock-for-codex`

1. **Replace `Indicator` with a small `KnockKnockClient`:**
   - Exposes `SetPending(int count)` and `Clear()`.
   - Tracks `lastPublishedCount` so it only writes/deletes `codex.json` on state transitions.
2. **Decide on tray icon behavior:**
   - Either keep a minimal tray icon (optional `--no-tray` flag) so the user can check status/exit the Codex watcher, **or** run headless as a silent watcher with a single-instance mutex (`Local\KnockKnockForCodex`).
3. **Optional hardening items noticed during review of `knock-knock-for-codex`:**
   - Guard `AlertContext.Poll` (`async void`) with a broader catch around background polling so unexpected exceptions never crash the watcher; use `pids[p.Id] = ...` instead of `pids.Add(...)` to handle PID reuse safely.
   - Remove the trailing space from `!line.Contains("method=turn/interrupt ")` in `ApprovalLog.cs` so end-of-line `method=turn/interrupt` records aren't skipped.
   - Pass `CultureInfo.InvariantCulture` to `DateTime.UtcNow.ToString("yyyy/MM/dd", ...)` in `tests/Tests.cs`.

---

## Verification Checklist for Codex

After updating `knock-knock-for-codex`:

1. **Unit tests:** Verify `KnockKnockClient` writes valid `codex.json` into a temp directory (`KNOCK_KNOCK_ALERTS_DIR`), updates `detail` on `1 → 2 → 1`, does **not** rewrite `codex.json` when polled again with the same count after `codex.json` was manually deleted, and deletes `codex.json` on `0` and on `Dispose`.
2. **Live integration test with `KnockKnock.exe`:**
   - Start `KnockKnock.exe` and the updated Codex watcher.
   - Trigger 1 approval in Codex → Knock Knock displays **"Codex needs your permission / 1 approval pending · Open Codex"**.
   - Trigger a 2nd approval → updates to **"2 approvals pending"**.
   - Click the row in Knock Knock → Codex comes to the foreground and the alert stays visible until answered.
   - Answer both approvals → Knock Knock hides automatically.
   - Kill the Codex watcher while an alert is active → Knock Knock prunes the stale `codex.json` via `ownerPid` within ~1 second.

---

## Notes for Other Producers

- Any other app (such as Antigravity hooks or custom scripts) can write its own `<id>.json` in `%LOCALAPPDATA%\KnockKnock\alerts\` without colliding with `codex.json`.
- For non-blocking notifications (like an agent finishing a reply), set `"clearOnFocus": true` so simply switching back to that app clears the alert automatically.
