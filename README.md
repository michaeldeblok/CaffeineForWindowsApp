# Caffeine for Windows App

<img src="Resources/caffeine-256.png" width="96" alt="Caffeine for Windows App icon">

Keeps an Azure Virtual Desktop or Windows 365 session from hitting the idle timeout, from outside the session. It runs on the Windows desktop that hosts the Windows App client and sends the keepalive into the client window. Nothing gets installed inside the Cloud PC.

## Download

Take the current build from [Releases](https://github.com/michaeldeblok/CaffeineForWindowsApp/releases/latest). The zip holds the exe, the default ini, the installer and this README.

## Why it runs outside

The session host decides when a session is idle, and it measures from the last input that session received. A process inside the session resets that clock with `SendInput`. The client has to do the work when you cannot install anything inside: the Windows App turns keyboard input into RDP keyboard events, and the host counts those as user input. Same lever as [Caffeine for Citrix Workspace](https://github.com/andyjmorgan/CaffeineForCitrixWorkspace), which pushes F15 through Citrix's CCM COM API.

## How it works

Two delivery paths run on each tick, in this order.

1. `PostMessage(WM_KEYDOWN)` and `WM_KEYUP` with F15 to every window of the Windows App process, child windows included. The RDP ActiveX (`rdclientax.dll`) lives inside that window tree, and the container class varies between builds, so discovery is process-based. Posted messages need no focus, which means this path works while the session window is minimized and while the local desktop is locked.
2. `SendInput` with keyboard focus moved onto the session's input window, for clients whose window procedure ignores posted keys. The tool learns which window holds focus while a session is in front or is fed through the dance, and background keys land on that same window, minus the activation: no window comes to the front, nothing flashes in the taskbar, and the previous focus returns within milliseconds. Candidates go best-first (learned window, `IHWindowClass`, `TscShellAxHostClass`, remembered focus window, top-level), and only a delivery onto a session input window counts as real input. The activation dance remains as a fallback and for minimized windows, behind the idle and gap gates.

The log records which path delivered and how many windows accepted the message.

## Multiple sessions

Every session window gets a posted key on every tick, minimized or not. A minimized window reports a bogus off-screen rectangle to `GetWindowRect`, so builds before 1.2.0 silently dropped minimized sessions from the list; 1.2.0 keeps them.

The SendInput path reaches every non-minimized window, focused on its RDP input child, once per `ClientMaxInputGapSeconds` period - and all background windows on the same tick, one burst per period, because a background client reacts to a key with a taskbar flash and the host only needs input inside its disconnect policy. `ClientBackgroundInjection=0` switches to the visible activation dance, which the idle gate keeps away from an active desktop.

`ClientMaxInputGapSeconds` (default 180) sets that burst cadence, rounded up to the tick: at a 120-second tick, 180 lands one burst about every four minutes. `0` silences background injection entirely, leaving posted keys only - quiet, but a host that ignores posted keys will then disconnect. A host with a five-minute disconnect time survives 180 plus one tick: 240 seconds, inside a 300-second policy. To stop all focus changes and sounds while testing whether a host survives on posted keys alone, set `ClientFallbackToSendInput=0`.

A minimized window cannot take a focus change. `ClientRestoreMinimized` (default 1) restores one briefly when its gap runs out, sends the key, and minimizes it again.

Sessions that share one window as tabs receive input only in the active tab. `--status` prints the window count: one top-level window with several sessions open means tabs, and opening each session in its own window fixes it.

## Requirements

- Windows 10 or 11 with .NET Framework 4.8.
- The Windows App client open and connected. Minimized is fine. Closed is not: closing the client disconnects the session, and `MaxDisconnectionTime` applies from that moment.
- No administrator rights for a per-user install.

## Install

Per-user, no admin, on the desktop that runs Windows App:

```powershell
Expand-Archive .\CaffeineForWindowsApp-1.7.1.zip -DestinationPath .
cd CaffeineForWindowsApp-1.7.1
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
- `TimerIntervalSeconds` default `120`. Minimum 15.
- `Mode` default `auto`. `client` forces the outside path. `session` is for the case where you can install inside a Cloud PC after all, and `auto` picks session only when the process runs in an RDP session.
- `ClientFallbackToSendInput` default `1`. Enables the second delivery path.
- `ClientFallbackIdleSeconds` default `60`. Local idle time required before the SendInput path may take focus. `0` takes focus on every tick.
- `ClientMaxInputGapSeconds` default `180`. Seconds between real-input bursts into the background session windows, rounded up to the tick; it is also the worst-case time a window goes without real input. `0` silences background injection entirely, leaving posted keys only.
- `ClientRestoreMinimized` default `1`. Restore a minimized session window briefly when its gap runs out, then minimize it again.
- `ClientBackgroundInjection` default `1`. Inject the key into the session's input window without activating it, one burst per gap period. `0` uses the visible activation dance instead.
- `SkipWhenActiveSeconds` default `0`. Set 60 to skip a tick while you have been typing on the local desktop.
- `DebugLog` default `0`.

Restart the app after editing the file.

## Verify it works

```powershell
CaffeineForWindowsApp.exe --selftest
```

Run it while connected. The report lists every client window it can see with class and handle, posts F15 to each, and states how many accepted the message. The window list is the useful part: if the Windows App changes its window tree in a future build, the report shows it.

`--status` prints the resolved mode, session name, local idle time and the same window list. `--once` sends a single keepalive and exits with code 0 or 1, which suits a scheduled task.

Set `TimerIntervalSeconds=60`, leave the session untouched for longer than the host's idle limit, and watch it stay connected. The log at `%LOCALAPPDATA%\CaffeineForWindowsApp\logs\caffeine.log` shows each tick and which path delivered.

## The dials you may not control

Two host-side settings produce the same symptom, and both are worth checking before blaming the tool.

- `MaxIdleTime` under `HKLM\SOFTWARE\Policies\Microsoft\Windows NT\Terminal Services` (Intune: Session Time Limits) disconnects an active but idle session. This is the setting the keepalive defeats. Setting it to `0` removes the need for any caffeine when you own the host pool.
- `KeepAliveEnable` and `KeepAliveInterval` keep the RDP transport alive across a quiet network. They do not reset the user-input idle timer, so they solve a different problem.

Windows 365 can hibernate or shut down a Cloud PC on disconnect. Preventing the idle disconnect also prevents that hibernation.

## Troubleshooting

- `no Windows App or Remote Desktop session window`: the client is closed or connected under a different user. Start the client, sign in, and run `--selftest` again.
- `PostMessage refused by every window`: every `PostMessage` call failed, which points at a window handle that closed mid-tick. The next tick picks up the new window.
- The session still drops with the client minimized: this build ignores posted keys, and SendInput cannot reach a minimized window. Leave the client window visible, or set `ClientFallbackIdleSeconds=0` and keep it in front.
- One session out of several still drops: run `--status` and find that session's window. Minimized windows receive posted keys; if the host ignores them for that window, bring it back up so the SendInput pass can reach it.
- The session drops while you work locally for long stretches: a background window goes at most `ClientMaxInputGapSeconds` without real input, whatever the idle gate says. Set it below the host's disconnect time; a five-minute policy needs 240 or less, and a tighter one needs less.
- Log says `focus not taken`: Windows refused the focus change, so the tick injected nothing rather than send the key into whatever was in front. The gap clock keeps running and the next tick retries. Repeats every tick mean the client holds the foreground; run the tool in the same user session as the client and check for topmost windows over it.
- The log shows a keepalive every interval and the session drops anyway: a different policy is in force. Compare the host pool RDP properties with the Intune session time limits.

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

MIT. See [LICENSE](LICENSE).
