# CtrlDeck — plan

A Stream Deck–style touch panel for a Windows PC, running on an old rooted Android
phone that sits on the desk, in **landscape**. Built once, to be stable and extended for years.

## 1. Goals

- Works like a dedicated device: always on, full screen, starts by itself, recovers by itself.
- Live buttons that show state (mic muted, what's playing, volume), not just fire-and-forget.
- New features get added often, so the design favours clear contracts and easy extension.
- No compromise on features; memory/size of the stack is not a constraint.

## 2. Architecture

```
 Phone (Android, rooted)                              PC (Windows 10/11)   
 ┌───────────────────────────────────────┐            ┌──────────────────────────────┐
 │ CtrlDeck app (Kotlin wrapper)         │            │ CtrlDeck Agent (.NET 10)     │
 │  └ WebView: deck UI (Svelte + TS)     │            │  tray app, starts at logon   │
 │      ws://127.0.0.1:7700/ui           │            │  Windows audio, media, input │
 │                 │                     │            │  foreground app, stats       │
 │ Debian chroot   ▼                     │  Tailscale │          │                   │
 │  CtrlDeck Hub (.NET 10, linux-arm64)  │◄───────────┼──────────┘ ws://<phone>:7700/agent
 │   serves UI, keeps config + state,    │ (PC dials  │  (outbound, auto-reconnects  │
 │   relays actions, runs page logic     │  out)      │   after sleep/wake)          │
 └───────────────────────────────────────┘            └──────────────────────────────┘
```

- **Hub on the phone** (always on): serves the UI, caches config and last-known state,
  decides which page is shown, relays button presses to the agent, pushes state to the UI.
  Listens on `127.0.0.1:7700` only. The deck app reaches it as localhost; the PC reaches it
  through Tailscale (userspace tailscaled forwards tailnet connections to localhost). Not on the LAN.
- **Agent on the PC**: does everything that needs Windows. It **dials out** to the hub and
  retries forever, so PC sleep/wake, reboots and network changes heal by themselves.
- **Deck UI**: web UI (fast to change) in a **native Android wrapper** for kiosk behaviour.
- When the PC is off/asleep the deck still shows its layout, an "offline" indicator, and
  greys out PC buttons.

### Stack (chosen for stability and no feature ceiling)

| Part | Tech |
|---|---|
| Protocol | Versioned JSON over WebSocket; C# records in `CtrlDeck.Protocol`; TypeScript types generated from them |
| Hub | C# / .NET 10 LTS, ASP.NET Core (Kestrel WebSockets), self-contained linux-arm64 |
| Agent | C# / .NET 10 LTS, `net10.0-windows`, WinForms tray, CsWinRT; self-contained single file |
| UI | Svelte 5 + TypeScript + Vite |
| Android wrapper | Kotlin, minimal: WebView + screen pinning + vibration + keep-screen-on |
| Tests | xUnit (protocol, hub, agent logic), Vitest (UI), contract tests across hub↔agent |

Not using Native AOT: it blocks runtime plugin loading, which later integrations need.

## 3. v1 features

| # | Feature | How (PC side) |
|---|---|---|
| 1 | Connection that heals itself + online/offline light | Agent reconnect loop with backoff, heartbeats both ways, hub keeps last state |
| 2 | Dedicated-device behaviour: full screen, starts at boot, screen on while charging, dims when idle and at night, haptic tap | Android wrapper (screen pinning, FLAG_KEEP_SCREEN_ON, Vibrator), schedule in config |
| 3 | Mic mute with live state | Core Audio `IAudioEndpointVolume` on default capture device + change callback |
| 4 | Media controls + now playing (title, artist, art) | WinRT `GlobalSystemMediaTransportControlsSessionManager` |
| 5 | Master + per-app volume sliders, output device switch | Core Audio sessions (`IAudioSessionManager2`), `IPolicyConfig` for default device |
| 6 | Actions: hotkey, open app/URL/folder, type text, run script | `SendInput`, `ShellExecute`, process launch with result feedback on the key |
| 7 | Multi-actions with delays | Sequence runner in the agent |
| 8 | Pages, folders, per-app profiles that switch with the foreground app | `SetWinEventHook(EVENT_SYSTEM_FOREGROUND)` → hub picks page |
| 9 | Toggle keys (two states), tap vs hold (and double-tap) | Key logic in hub/UI |
| 10 | System stats (CPU, RAM, GPU load/temp) + lock, sleep, screenshot | PDH counters, NVML (NVIDIA), `LockWorkStation`, `SetSuspendState`, Win+Shift+S |

### Later (designed for, not built in v1)
Timer/Pomodoro · window layout presets · Discord (RPC) mute/deafen with state · OBS · Home
Assistant · Do Not Disturb · visual layout editor (desktop app) · plugin API · profile export.

## 4. Configuration

- One file `config/deck.json` (start from `config/deck.example.json`; your own copy is not tracked by git), validated by `config/deck.schema.json` (autocomplete in VS Code).
- Source of truth on the PC; the agent watches it and pushes changes to the hub → the deck
  **reloads instantly**. The hub keeps the last good copy so the deck works when the PC is off.
- Shape: `pages[]` (grid 5×3 + side strip in landscape) → `keys[]` with `action`, optional
  `toggle`/`hold`/`doubleTap`, `icon`, `label`, live `binding` (e.g. `mic.muted`);
  `profiles[]` map foreground app → page; `settings` (dim schedule, haptics).
- Bad config never breaks the running deck: validation errors are shown, old config stays.

## 5. Protocol (summary; full spec in `docs/PROTOCOL.md`)

Envelope: `{ "v": 1, "type": "...", "id": "...", "payload": { ... } }`.

- `hello` / `welcome` (auth with a shared token for the agent; version check)
- `config.push` (agent → hub), `config.current` (hub → UI)
- `state.patch` (agent → hub → UI): `mic`, `media`, `volume.master`, `volume.sessions`,
  `audio.devices`, `foreground`, `stats`, `agent.online`
- `key.event` (UI → hub): pressed / released / held, with key id
- `action.invoke` (hub → agent), `action.result` (agent → hub → UI, for success/fail flash)
- `ping` / `pong` heartbeats; missed heartbeats mark a peer offline

## 6. Phone side

- Hub runs in the Debian chroot, started and kept alive by the existing watchdog
  (`/usr/local/sbin/start-ctrldeck-hub` in `services.list`). Logs to `/var/log/ctrldeck-hub.log`.
- Deck app installed with `pm install`. It is an ordinary app, not the home screen, so the phone
  stays usable. A root boot script opens it and pins it (`am task lock`, no confirmation prompt);
  opened by hand it asks Android to pin itself. "Leave deck" unpins and shows the normal launcher.
- Screen stays on only while charging; dims at night; LCD so burn-in risk is low (UI still
  shifts a few pixels periodically).

## 7. PC side

- Agent installed to `%LOCALAPPDATA%\CtrlDeck`, started at logon by a Task Scheduler task
  (normal user, not elevated, so input works in normal apps). Tray icon: status, reload
  config, open logs, quit. Logs rotate in `%LOCALAPPDATA%\CtrlDeck\logs`.
- Token and hub address in `%LOCALAPPDATA%\CtrlDeck\agent.json`.

## 8. Repo layout

```
ctrldeck/
  docs/            PLAN.md, PROTOCOL.md
  src/CtrlDeck.Protocol/   shared message types (+ TS type generation)
  src/CtrlDeck.Hub/        ASP.NET Core hub (linux-arm64)
  src/CtrlDeck.Agent/      Windows tray agent
  tests/                   xUnit + contract tests
  ui/                      Svelte deck UI
  android/                 Kotlin wrapper app
  config/                  deck.example.json, deck.schema.json
  scripts/                 build + deploy (hub to the phone, app install, agent install)
```

## 9. How it gets built

1. **Foundation (me):** install .NET 10 SDK, check Android SDK, create repo, write
   `PROTOCOL.md`, build `CtrlDeck.Protocol` + TS generation, config schema + sample config.
2. **Parallel (3 agents, separate folders, same contract):**
   - A: Hub + deck UI (runs in a desktop browser with a fake agent for testing).
   - B: PC agent (audio, media, input, foreground, stats; unit tests).
   - C: Android wrapper app.
3. **Integration (me):** deploy hub to the phone, install app, install agent on the PC, run
   end-to-end checks (each v1 feature, plus sleep/wake and phone reboot recovery).

## 10. Done means

Every v1 feature works on the real devices; the deck survives PC sleep/wake, PC reboot,
phone reboot and Wi-Fi drops without anyone touching it; config edits show up on the deck
within a second; tests pass.
