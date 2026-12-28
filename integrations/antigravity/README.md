# Antigravity Integration for Knock Knock (Legacy Local Helper)

> **Moved:** The full Antigravity integration now lives in its dedicated companion repository: **[shaimach/knock-knock-for-antigravity](https://github.com/shaimach/knock-knock-for-antigravity)**.
>
> `knock-knock-for-antigravity` supports both **local Windows** and **remote Linux/SSH** Antigravity sessions (via the Knock Knock Remote Bridge) and adds configurable **permission-prompt heuristics** with stateless `delayMs` debouncing.

The legacy Windows-only helper in this folder remains here for reference.

Connects Google Antigravity global lifecycle hooks (`~/.gemini/config/hooks.json`) directly to **Knock Knock** with zero background daemon.

## What triggers alerts

| Antigravity event | Alert behavior | How it clears |
|---|---|---|
| **Turn finished** (`Stop`, non-cancel) | Shows *"Antigravity has a message"* with the workspace folder name (`priority: 5`) | Clears automatically when you focus Antigravity (`clearOnFocus`), click the alert (`clearOnClick`), start a new turn (`PreInvocation`), or click `×`. |
| **Error stop** (`Stop`, `ERROR`) | Shows *"Antigravity hit an error"* with the workspace folder name (`priority: 5`) | Same as above. |
| **Question prompt** (`PreToolUse` on `ask_question`) | Shows *"Antigravity has a question"* (`priority: 8`) | Clears automatically when you answer (`PostToolUse` on `ask_question`) or click `×`. |
| **User cancel** (`Stop`, `USER_CANCELED`) | Stays quiet | Clears any pending alert for that conversation. |

> **Note on interactive permission prompts:** Antigravity does not currently expose a dedicated lifecycle hook for mid-turn permission prompts (`PreToolUse` runs before every tool call, including auto-approved calls). If Antigravity adds a permission-prompt hook in the future, it can plug straight into this same handler.

## Install

```powershell
.\integrations\antigravity\build.ps1
.\integrations\antigravity\install.ps1
```

This compiles `KnockKnockAntigravityHook.exe` (fast ~30 ms native .NET Framework helper, no PowerShell startup lag on `PreInvocation`), installs it to `%LOCALAPPDATA%\Programs\Knock Knock\`, and merges the `knock-knock` hook block into `%USERPROFILE%\.gemini\config\hooks.json`.
