# CtrlDeck

A Stream Deck–style touch panel for a Windows PC, running on an old Android phone that sits
on the desk in landscape. Live buttons that show state (mic muted, what's playing, volume,
PC load), not just fire-and-forget shortcuts.

## What it does

- Mic mute with live state, media controls with now playing, master and per-app volume,
  audio output switching
- Hotkeys, typing text, opening apps/URLs/folders, running scripts, multi-step actions
- Pages, folders and per-app profiles that switch with the foreground window
- Tap, hold and double-tap per key; toggle keys
- CPU/RAM/GPU stats, lock, sleep, screenshot
- Kiosk behaviour on the phone: starts at boot, screen on while charging, idle and night
  dimming, haptic feedback
- Recovers by itself from PC sleep/reboot, phone reboot and network drops

## How it fits together

```
 Phone (Android, rooted)                         PC (Windows 10/11)
 ┌──────────────────────────────────┐            ┌─────────────────────────────┐
 │ CtrlDeck app (Kotlin, pinned)    │            │ CtrlDeck Agent (.NET 10)    │
 │  └ WebView: deck UI (Svelte)     │            │  tray app, starts at logon  │
 │ Debian chroot:                   │  Tailscale │  audio, media, input,       │
 │  CtrlDeck Hub (.NET 10)          │◄───────────┤  foreground app, stats      │
 │  serves UI, config, state        │  (agent    │                             │
 └──────────────────────────────────┘  dials out)└─────────────────────────────┘
```

- **Hub** (`src/CtrlDeck.Hub`): runs on the phone, serves the UI on `127.0.0.1:7700`, keeps
  the layout and the last state, handles navigation, relays key presses to the agent.
- **Agent** (`src/CtrlDeck.Agent`): Windows tray app; Core Audio, media sessions, SendInput,
  foreground window, stats. Connects out to the hub and reconnects forever.
- **Deck UI** (`ui/`): Svelte 5 + TypeScript.
- **Android app** (`android/`): thin Kotlin wrapper — full-screen WebView, screen pinning, native
  bridge for vibration, brightness and keep-screen-on.
- **Protocol** (`src/CtrlDeck.Protocol`, `docs/PROTOCOL.md`): versioned JSON over WebSocket;
  TypeScript types are generated from the C# records (`tools/CtrlDeck.TsGen`).

The design is in `docs/PLAN.md`; every message and the config format are in `docs/PROTOCOL.md`.

## Requirements

- PC: Windows 10/11, .NET 10 SDK, Node.js (to build the UI), Android SDK + JDK 21 (to build the app)
- Phone: rooted Android with a Debian (or similar) arm64 chroot, reachable from the PC
  (the hub listens on localhost only; Tailscale forwards tailnet connections to it)

## Build and test

```powershell
dotnet build CtrlDeck.slnx
dotnet test CtrlDeck.slnx
cd ui; npm ci; npm test; npm run build
cd ../android; ./gradlew assembleRelease testDebugUnitTest
```

## Set up

1. **Hub:** `scripts/publish-hub.ps1` builds the linux-arm64 hub with the UI. On the phone,
   run `scripts/phone-prepare.sh` (creates `/etc/ctrldeck/hub.json` with a random token), copy
   `artifacts/hub/*` and `scripts/start-ctrldeck-hub` to `~/hubdeploy`, then run
   `scripts/phone-deploy-hub.sh` as root. The starter is idempotent; run it from your init or
   watchdog.
2. **App:** copy the APK to the phone as `~/ctrldeck.apk` and run `scripts/phone-install-app.sh`
   as root (installs it, turns on Android screen pinning and opens it). The phone keeps its
   own launcher. To open and pin the deck at boot without a confirmation prompt, have a root
   boot script run `am start -n app.ctrldeck.panel/.MainActivity --ez system_pin true` and then
   `am task lock <task id>`. Hold the top-left corner for 3 s for the native settings dialog
   (hub URL, pinning, "Leave deck").
3. **Agent:** `scripts/install-agent.ps1 -HubUrl ws://<phone>:7700/ws/agent -Token <token from hub.json>`
   (add `-InstallDir <folder>` for a portable install). It registers a non-elevated logon task.
4. **Layout:** the installer creates `config/deck.json` from `config/deck.example.json`. Edit it
   (VS Code validates it against `config/deck.schema.json`); the deck reloads within a second.

## License

MIT — see [LICENSE](LICENSE).
