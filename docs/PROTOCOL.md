# CtrlDeck protocol v1

The hub (phone), agent (PC) and UI (deck screen) talk only through these messages.
The C# records in `src/CtrlDeck.Protocol` are the source of truth; `ui/src/lib/protocol.ts`
is generated from them (`tools/CtrlDeck.TsGen`). Example messages live in
`docs/protocol-fixtures/` and are checked by tests on both sides.

## 1. Transport

- WebSocket, UTF-8 JSON text frames, `camelCase` property names, enums as camelCase strings.
- Hub listens on `127.0.0.1:7700` (plain HTTP/WS; Tailscale forwards tailnet connections to it).
  - `GET /` and static files → deck UI
  - `GET /healthz` → `200 ok`
  - `WS /ws/ui` → deck UI clients (any number; the phone app, or a PC browser for testing)
  - `WS /ws/agent` → the PC agent (one at a time; a new authenticated agent replaces the old)
- Unknown message types are ignored (forward compatible). Unknown properties are ignored.
- Every message uses the envelope:

```json
{ "v": 1, "type": "state.patch", "id": "optional-correlation-id", "ts": 1795860000000, "payload": { } }
```

`ts` is sender time in Unix milliseconds. `id` is optional except where noted.

## 2. Liveness

- Each side sends `ping` every **10 s**; the receiver answers `pong` with the same `id`.
- A peer that sends nothing for **30 s** is considered gone and the socket is closed.
- The agent reconnects forever: backoff 1 s, 2 s, 4 s … capped at 15 s, reset after a
  successful `welcome`. It also reconnects immediately after Windows resumes from sleep.
- The UI reconnects the same way (cap 5 s); while disconnected it shows the last layout greyed out.

## 3. Handshake

First message on any socket must be `hello`. The hub answers `welcome`, or `error` and closes.

| type | direction | payload |
|---|---|---|
| `hello` | agent→hub | `{ role: "agent", token, agentVersion, machine, capabilities: string[] }` |
| `hello` | ui→hub | `{ role: "ui", clientVersion, screen: { width, height } }` |
| `welcome` | hub→any | `{ hubVersion, protocol: 1 }` |
| `error` | hub→any | `{ code, message }` codes: `badToken`, `badHello`, `unsupportedVersion`, `invalidConfig`, `internal` |

After `welcome` to a UI, the hub immediately sends `snapshot`.
After `welcome` to the agent, the hub sends nothing until the agent pushes config/state;
the agent should send `config.push` and a full `state.patch` right away.

## 4. Messages after the handshake

### Agent ↔ hub

| type | direction | payload |
|---|---|---|
| `config.push` | agent→hub | `{ config: DeckConfig, source: string }` — hub validates; on success stores it, answers `config.accepted { hash }` and sends `snapshot` to all UIs; on failure answers `error { code: "invalidConfig", message }` and keeps the old config |
| `config.accepted` | hub→agent | `{ hash }` |
| `state.patch` | agent→hub | `{ patch: StatePatch }` — hub merges and forwards to UIs |
| `action.invoke` | hub→agent | `{ invocationId, keyId, trigger, action: Action }` |
| `action.result` | agent→hub | `{ invocationId, ok: boolean, message?: string }` — hub forwards to UIs as `key.feedback` |

### UI ↔ hub

| type | direction | payload |
|---|---|---|
| `snapshot` | hub→ui | `{ config: DeckConfig \| null, state: DeckState, view: View }` |
| `state.patch` | hub→ui | `{ patch: StatePatch }` |
| `view` | hub→ui | `View` — current page changed (navigation or per-app profile) |
| `key.trigger` | ui→hub | `{ pageId, keyId, trigger: "tap" \| "hold" \| "doubleTap" }` |
| `control.set` | ui→hub | `{ pageId, controlId, value: number (0..1), final: boolean }` — slider moves; hub throttles to the agent (max 20/s, always sends `final`) |
| `page.select` | ui→hub | `{ pageId }` — manual navigation (`"back"` pops a folder) |
| `key.feedback` | hub→ui | `{ keyId, ok: boolean, message?: string }` |

## 5. State

`DeckState` is a set of independent domains. A `StatePatch` contains any subset of domains;
**each domain present replaces that domain completely** (no deep merge). Absent = unchanged.
The hub owns `agent`, `toggles` and `hub`; the agent owns everything else.

```ts
DeckState = {
  hub:     { version: string, uptimeSec: number }
  agent:   { online: boolean, machine?: string, version?: string, lastSeen?: number }
  mic:     { available: boolean, muted: boolean, deviceName?: string }
  media:   { available: boolean, playing: boolean, app?: string, title?: string, artist?: string,
             album?: string, artDataUrl?: string, canNext: boolean, canPrevious: boolean }
  volume:  { master: { level: number, muted: boolean },        // level 0..1
             sessions: [{ id: string, app: string, name: string, level: number, muted: boolean,
                          iconDataUrl?: string }] }
  audioDevices: { outputs: [{ id, name, isDefault }], inputs: [{ id, name, isDefault }] }
  foreground:   { process: string, title?: string }            // e.g. "Code.exe"
  stats:   { cpuLoad: number, ramUsedGb: number, ramTotalGb: number,
             gpu?: { name: string, load: number, tempC: number, vramUsedGb: number, vramTotalGb: number } }
  toggles: { [keyId: string]: boolean }                        // hub-tracked toggle keys
}
```

Rates: `stats` every 2 s; `volume`/`mic`/`media` on change (debounced 50 ms);
`artDataUrl` only included when the track changes and in full syncs (≤ 256 px JPEG/PNG).
Because a patch replaces the whole `media` domain, the **hub keeps the art**: if an incoming
`media` has no `artDataUrl` and the same `app`, `title` and `artist` as the current one, the hub
copies the current `artDataUrl` into it before storing and forwarding.
`media.app` is the media session's app id (e.g. `Spotify.exe`, `Brave.UserData.Default`), not
necessarily an exe name. `ping`/`pong` payload is `{}`.
When the agent disconnects the hub sets `agent.online=false` and keeps the other domains
(UI shows them as stale).

`View = { pageId: string, folderStack: string[], reason: "default" | "manual" | "profile" }`

## 6. Configuration (`DeckConfig`)

Lives in `config/deck.json` on the PC, validated by `config/deck.schema.json`.

```ts
DeckConfig = {
  version: 1
  settings: {
    haptics: boolean                 // vibrate on press (default true)
    idleDimSeconds: number           // dim after no touch (default 120; 0 = never)
    idleBrightness: number           // 0..1 (default 0.25)
    night?: { from: "HH:mm", to: "HH:mm", brightness: number }   // e.g. 23:00–07:00, 0.05
    pixelShift: boolean              // shift UI by a few px every 10 min (default true)
    holdMs: number                   // hold threshold (default 500)
    doubleTapMs: number              // double-tap window (default 300)
  }
  defaultPage: string
  pages: Page[]
  profiles: [{ process: string, page: string }]   // foreground process name → page (case-insensitive)
}

Page = {
  id: string, name: string
  parent?: string                    // set = this page is a folder inside `parent` (shows a Back key)
  keys: Key[]                        // grid is 5 columns × 3 rows in landscape
  strip?: Control[]                  // optional side strip (right side in landscape)
}

Key = {
  id: string, row: 0..2, col: 0..4, colSpan?: 1..5, rowSpan?: 1..3
  label?: string                     // may contain {state.path} templates, e.g. "{stats.cpuLoad:pct}"
  icon?: string                      // emoji, builtin icon name ("mic", "play" …), or data:/https URL
  color?: string                     // CSS colour for the key background
  action?: Action                    // on tap
  hold?: Action                      // on hold (≥ holdMs)
  doubleTap?: Action
  toggle?: { on: Action, off: Action, state?: string }   // state = boolean state path (e.g. "mic.muted");
                                     // without it the hub tracks the toggle in state.toggles[keyId]
  active?: string                    // boolean state path that shows the key as "active" (e.g. "media.playing")
  widget?: "nowPlaying" | "stats" | "clock"   // live tile instead of a plain key
}

Control =
  | { type: "slider", id: string, target: "master" | string /* "app:Spotify.exe" */, label?: string }
  | { type: "nowPlaying", id: string }
  | { type: "stats", id: string }

Action =
  | { type: "hotkey", keys: string }                       // "Ctrl+Shift+M", "Win+Shift+S", "MediaPlayPause"
  | { type: "open", target: string, args?: string }        // app path, URL, folder, file, shell: URI
  | { type: "text", text: string }                         // types the text (Unicode)
  | { type: "run", command: string, args?: string, cwd?: string,
      shell?: "none" | "cmd" | "powershell", hidden?: boolean }  // ok = exit code 0
  | { type: "multi", steps: (Action | { type: "delay", ms: number })[] }
  | { type: "media", command: "playPause" | "next" | "previous" | "stop" }
  | { type: "mic", command: "toggleMute" | "mute" | "unmute" }
  | { type: "volume", target: "master" | string, command: "set" | "up" | "down" | "toggleMute", value?: number, step?: number }
  | { type: "audioOutput", device: string }               // device name substring, or "next" to cycle
  | { type: "system", command: "lock" | "sleep" | "screenshot" | "showDesktop" }
  | { type: "page", page: string }                         // hub-local: go to page / open folder
  | { type: "back" }                                       // hub-local: leave folder
```

Hub-local actions (`page`, `back`) never reach the agent. Everything else is sent as
`action.invoke`; if the agent is offline the hub answers the UI with
`key.feedback { ok: false, message: "PC offline" }`.

### Hotkey syntax
A chord is modifiers and one key joined by `+`: `Ctrl`, `Shift`, `Alt`, `Win` plus a key
(`A`–`Z`, `0`–`9`, `F1`–`F24`, `Enter`, `Esc`, `Tab`, `Space`, `Backspace`, `Delete`,
`Home`, `End`, `PageUp`, `PageDown`, `Up`, `Down`, `Left`, `Right`, `` ` ``, `-`, `=`, `[`, `]`,
`;`, `'`, `,`, `.`, `/`, `\`, `PrintScreen`, `MediaPlayPause`, `MediaNext`, `MediaPrevious`,
`VolumeUp`, `VolumeDown`, `VolumeMute`). Space-separated chords are pressed in sequence:
`"Ctrl+K S"` = Ctrl+K, then S. Matching is case-insensitive.

### Built-in icon names
The UI ships an icon for each of these (anything else is shown as given: emoji, or an image
if it starts with `data:` or `https:`):
`mic`, `micOff`, `play`, `pause`, `playPause`, `stop`, `previous`, `next`, `speaker`,
`speakerOff`, `headphones`, `volumeUp`, `volumeDown`, `code`, `globe`, `terminal`, `folder`,
`folderOpen`, `back`, `home`, `screenshot`, `desktop`, `lock`, `sleep`, `power`, `build`,
`search`, `git`, `download`, `upload`, `save`, `settings`, `timer`, `camera`, `cameraOff`,
`discord`, `spotify`, `chat`, `mail`, `calendar`, `star`, `bolt`, `cpu`, `gpu`.

### Template syntax in labels
`{path}` inserts a state value; `{path:pct}` formats 0..1 as a percent, `{path:int}` rounds,
`{path:1}` one decimal. Unknown paths render as `–`.

## 7. Navigation and profiles (hub)

- Start on `defaultPage`.
- `page.select` / `page` action → `view.reason = "manual"`; folders push onto `folderStack`.
- When `foreground.process` **changes** and matches a profile, the hub switches to that page
  (`reason = "profile"`). If no profile matches, it returns to `defaultPage` only if the
  current view came from a profile. A manual choice stays until the next foreground change.

## 8. Android bridge (wrapper app ↔ deck UI)

The Android wrapper injects `window.CtrlDeckNative` into the WebView before the UI loads.
The UI must work without it (desktop browser): every call is optional and has a fallback.

```ts
interface CtrlDeckNative {
  vibrate(ms: number): void;            // short haptic tick; UI uses 12–20 ms per press. Fallback: navigator.vibrate
  setBrightness(level: number): void;   // 0..1 screen brightness for this window; -1 = system default.
                                        // Fallback: a black overlay with matching opacity
  keepScreenOn(on: boolean): void;      // UI calls true at start; wrapper only honours it while charging
  getInfo(): string;                    // JSON: { appVersion, android, model, charging: boolean, battery: number }
  openLauncherChooser(): void;          // leaves the deck: unpins it and shows the normal home screen
}
```

The wrapper also dispatches `window.dispatchEvent(new CustomEvent('ctrldeck-native', { detail }))`
with `detail = { type: "charging", charging: boolean }` when the charger state changes, and
`{ type: "resume" }` when the app returns to the foreground (UI should reconnect immediately).

Details (as implemented in `android/`):
- `getInfo().battery` is a whole percent 0–100, or -1 if unknown. Events are only sent after
  the page has loaded and `charging` only on a change, so the UI reads the **initial**
  charging state from `getInfo()`.
- `setBrightness`: negative or NaN → system default; otherwise clamped to 0.01–1 (0 would
  black out the LCD). `vibrate` is clamped to 1–100 ms.
- Keep-screen-on starts **on** (while charging) even before the UI calls `keepScreenOn`, so the
  deck stays visible while the hub is still starting.
- `openLauncherChooser()` unpins the deck (screen pinning) and opens the normal home screen.
  The name dates from when the deck was the home app.
- The wrapper only navigates within the hub's origin; the bridge is never exposed to other sites.

## 9. Security

- `/ws/agent` requires the shared token (32 random bytes, hex) from
  `/etc/ctrldeck/hub.json` on the phone and `%LOCALAPPDATA%\CtrlDeck\agent.json` on the PC.
- The hub only listens on `127.0.0.1`; it is reachable from the tailnet but not the LAN.
- The agent only executes actions that come from the hub over the authenticated socket.
