# Caffeine for Windows App

<img src="Resources/caffeine-256.png" width="96" alt="Caffeine for Windows App icon">

Keeps an Azure Virtual Desktop or Windows 365 session from hitting the idle timeout, from outside the session. It runs on the Windows desktop that hosts the Windows App client and sends the keepalive into the client window. Nothing gets installed inside the Cloud PC.

## Download

Take the current build from [Releases](https://github.com/michaeldeblok/CaffeineForWindowsApp/releases/latest). The zip holds the exe, the default ini, the installer and this README.

## Why it runs outside

The session host decides when a session is idle, and it measures from the last input that session received. A process inside the session resets that clock with `SendInput`. The client has to do the work when you cannot install anything inside: the Windows App turns keyboard input into RDP keyboard events, and the host counts those as user input. Same lever as [Caffeine for Citrix Workspace](https://github.com/andyjmorgan/CaffeineForCitrixWorkspace), which pushes F15 through Citrix's CCM COM API.

## How it works

Both the Windows App (`msrdc.exe` / `rdclientax.dll`) and classic Remote Desktop (`mstsc.exe` / `mstscax.dll`) host an `IHWindowClass` input child window backed by an internal RDP Input Manager (`CIM`). When a session window loses focus, `WM_KILLFOCUS` suspends `CIM` (unless `Allow Background Input` is enabled in the registry). Posting `WM_KEYDOWN` directly to a suspended `IHWindowClass` drops the key without sending an RDP input PDU and triggers `FlashWindow` + `MessageBeep`.

On every tick, Caffeine finds every session's `IHWindowClass` child (foreground, background, minimized, or tabbed) and posts a silent message sequence directly to that window:

1. If the session is already in front, it posts `WM_KEYDOWN` + `WM_KEYUP` for F15 (scancode `0x66`).
2. If the session is in the background or minimized, it posts `WM_SETFOCUS` -> `WM_KEYDOWN` -> `WM_KEYUP` -> `WM_KILLFOCUS` directly to `IHWindowClass`.

Because these are posted window messages rather than Win32 `SetFocus`, `SetForegroundWindow`, or `ShowWindow` calls:

- No window activates or steals focus from what you are working on.
- Minimized session windows stay minimized (no pop-up/minimize flash).
- No taskbar button flashes and no system beep fires (`CIM` is active while `WM_KEYDOWN` is processed).
- `WM_KILLFOCUS` calls `CIM->FlushInput()`, forcing the `TS_INPUT_PDU` / `FASTPATH_INPUT_PDU` out over the RDP wire immediately before suspending `CIM` again.
- The client's foreground-gated hooks (`keybd_event` sync, Raw Input registration, low-level keyboard hook) verify `GetForegroundWindow()` and skip themselves when the session is in the background.

The log records every session targeted on each tick along with its foreground, background, or minimized state.

## Multiple sessions

Every open session window (`msrdc.exe` and `mstsc.exe`) is kept alive simultaneously on every `TimerIntervalSeconds` tick (default `120`s — well inside a 5-minute idle policy; set `240` for a 4-minute cadence). Background and minimized sessions are handled identically without activating or restoring any window.

Sessions sharing one window as tabs with multiple `IHWindowClass` children are all targeted silently. If a client build only exposes one `IHWindowClass` for the active tab, `--status` notes it so you can open each session in its own window.

## Requirements

- Windows 10 or 11 with .NET Framework 4.8.
- The Windows App (or `mstsc.exe`) open and connected. Minimized is fine. Closed is not: closing the client disconnects the session, and `MaxDisconnectionTime` applies from that moment.
- No administrator rights for a per-user install.

## Install

Per-user, no admin, on the desktop that runs Windows App:

```powershell
Expand-Archive .\CaffeineForWindowsApp-1.8.0.zip -DestinationPath .
cd CaffeineForWindowsApp-1.8.0
.\install.ps1
```

The script copies the app to `%LOCALAPPDATA%\Programs\CaffeineForWindowsApp`, adds a Startup shortcut, and launches it. An amber coffee cup appears in the notification area. Right-click for Pause, Send keepalive now, Open log folder, About, Exit.

Every user on a shared jump box, from an elevated prompt or Intune:

```powershell
.\install.ps1 -Machine
```

That copies to Program Files and writes an HKLM Run entry, so each signed-in user gets a keepalive for their own client session.

Remove it with `.\install.ps1 -Uninstall`. Add `-Machine` when you installed that way.

## Configuration

`CaffeineForWindowsApp.ini` sits next to the exe. The app writes it with defaults on first run.

- `KeyValue` default `126` (F15). Any Windows virtual-key code works. F15 is the safe pick because no mainstream app binds it.
- `TimerIntervalSeconds` default `120`. Minimum `15`. Set below your host's shortest idle disconnect timeout (for a 5-minute policy, `120`–`240`).
- `Mode` default `auto`. `client` forces the outside path. `session` is for the case where you can install inside a Cloud PC after all, and `auto` picks session only when the process runs in an RDP session.
- `ClientLegacyFocusFallback` default `0`. Leave `0` to use silent `IHWindowClass` delivery with zero focus changes. Set `1` only to re-enable the legacy v1.7 `SendInput` / focus / restore fallback (which reads the legacy `ClientFallbackIdleSeconds`, `ClientMaxInputGapSeconds`, `ClientRestoreMinimized`, and `ClientBackgroundInjection` keys) for an unsupported client without `IHWindowClass`.
- `SkipWhenActiveSeconds` default `0` (session mode only). Set `60` to skip a tick while you have been typing inside the remote session.
- `KeepDisplayAwake` default `1` (session mode only).
- `DebugLog` default `0`.

Restart the app after editing the file. Existing v1.1–v1.7 configs containing `ClientFallbackToSendInput=1` are automatically upgraded in behavior to silent delivery without needing manual edits.

## Verify it works

```powershell
CaffeineForWindowsApp.exe --selftest
```

Run it while connected. The report lists every client window it can see with class and handle, tests silent `IHWindowClass` keepalive delivery, confirms foreground focus did not change, and reports the read-only RDP client registry settings (`Allow Background Input`, `RemoteDesktop_SuppressWhenMinimized`).

`--status` prints the resolved mode, session name, local idle time, and the same window list. `--once` sends a single keepalive and exits with code 0 or 1, which suits a scheduled task.

Leave a session untouched in the background (or minimized) for longer than the host's idle limit and watch it stay connected with zero focus flashes. The log at `%LOCALAPPDATA%\CaffeineForWindowsApp\logs\caffeine.log` shows each tick and every session targeted.

## The dials you may not control

Two host-side settings produce the same symptom, and both are worth checking before blaming the tool.

- `MaxIdleTime` under `HKLM\SOFTWARE\Policies\Microsoft\Windows NT\Terminal Services` (Intune: Session Time Limits) disconnects an active but idle session. This is the setting the keepalive defeats. Setting it to `0` removes the need for any caffeine when you own the host pool.
- `KeepAliveEnable` and `KeepAliveInterval` keep the RDP transport alive across a quiet network. They do not reset the user-input idle timer, so they solve a different problem.

Windows 365 can hibernate or shut down a Cloud PC on disconnect. Preventing the idle disconnect also prevents that hibernation.

## Troubleshooting

- `no Windows App or Remote Desktop session window`: the client is closed or connected under a different user. Start the client, sign in, and run `--selftest` again.
- `no IHWindowClass input host found`: the Windows App launcher/hub is open, but no Cloud PC or RDP session is actively connected, or a future client build renamed the RDP input window class. Run `--selftest` while connected and check the window tree output.
- The log shows a keepalive every interval and the session drops anyway: check that `TimerIntervalSeconds` is shorter than the host's `MaxIdleTime` policy (e.g., `120`s for a 5-minute policy), and compare the host pool RDP properties with Intune session time limits.
- Need the old focus-based `SendInput` fallback for a non-standard client: set `ClientLegacyFocusFallback=1` and `ClientFallbackToSendInput=1` in `CaffeineForWindowsApp.ini`.

## Build

```powershell
dotnet build .\CaffeineForWindowsApp.csproj -c Release
```

The project targets .NET Framework 4.8 so the exe runs without a runtime install. It builds on Linux with the .NET SDK and the `Microsoft.NETFramework.ReferenceAssemblies` package.

`tools/TestClient` builds a stand-in `msrdc.exe` that opens a window titled "Windows App" and records every key message it receives. `tools/wine-client-test.sh` runs both delivery paths against it under Wine, which is how client mode was verified without an AVD session.

## What it does not do

- It does not keep a disconnected session alive. Close the Windows App and `MaxDisconnectionTime` starts counting.
- It does not touch Citrix. Keep CaffeineV2 for ICA sessions.
- It does not change host policy. `MaxIdleTime=0` is the cleaner fix when you own the host.

## License

MIT + No Claude (MITNC-1.0). See [LICENSE](LICENSE).
