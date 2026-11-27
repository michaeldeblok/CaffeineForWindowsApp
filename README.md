# Caffeine for Windows App

Sends a keepalive keystroke so Azure Virtual Desktop and Windows 365 sessions do not look idle to the host's session timer. Same job as [Caffeine for Citrix Workspace](https://github.com/andyjmorgan/CaffeineForCitrixWorkspace), built for the Windows App client.

## How it differs from CaffeineV2

CaffeineV2 talks to Citrix's CCM COM API, enumerates ICA sessions, and injects F15 through `Session.Keyboard.SendKeyDown`. Citrix owns that API. Microsoft's Remote Desktop stack exposes nothing equivalent, so this build pulls the same lever with Win32 primitives.

**Session mode** calls `SendInput` to inject F15 into the input queue of the session it runs in. The session host stamps `GetLastInputInfo` with the current tick, which is the value `MaxIdleTime` and the AVD and Cloud PC idle policies read. `SetThreadExecutionState` keeps the session display awake.

**Client mode** finds the Windows App or Remote Desktop window on the local desktop and posts `WM_KEYDOWN` and `WM_KEYUP` for F15. The RDP client forwards the key to the host, so the host timer resets without a focus change.

Session mode is the one to deploy. It runs inside the Cloud PC and survives client upgrades. The web client and macOS work the same way, because the keepalive originates on the host.

## Requirements

- Windows 10 or 11 with .NET Framework 4.8 (present on supported builds).
- No administrator rights for a per-user install.
- No Citrix and no COM registration. Nothing touches the registry for a per-user install.

## Install

Per-user, no admin:

```powershell
Expand-Archive .\CaffeineForWindowsApp-1.0.0.zip -DestinationPath .
cd CaffeineForWindowsApp-1.0.0
.\install.ps1
```

The script copies the app to `%LOCALAPPDATA%\Programs\CaffeineForWindowsApp`, adds a Startup shortcut, and launches it. An amber coffee cup appears in the notification area. Right-click for Pause, Send keepalive now, Open log folder, About, Exit.

All users on a session host, from an elevated prompt or Intune:

```powershell
.\install.ps1 -Machine
```

That copies to Program Files and writes an HKLM Run entry, so every user who signs in gets a keepalive in their own session.

Remove it with `.\install.ps1 -Uninstall`. Add `-Machine` when you installed that way.

## Configuration

`CaffeineForWindowsApp.ini` sits next to the exe. The app writes it with defaults on first run.

- `KeyValue` default `126` (F15). Any Windows virtual-key code works. F15 is the safe pick because no mainstream app binds it.
- `TimerIntervalSeconds` default `120`. Minimum 15.
- `Mode` default `auto`. Accepts `session`, `client`, or `auto`. Auto picks session when the process runs inside an RDP, AVD, or Cloud PC session.
- `SkipWhenActiveSeconds` default `0`. Set 60 to skip a poke while the user produced input within the last minute.
- `KeepDisplayAwake` default `1`. Calls `SetThreadExecutionState` with `ES_DISPLAY_REQUIRED` so the session does not sleep or blank.
- `ClientFallbackToSendInput` default `1`. Client mode only: when posting to the window is not enough, focus it briefly and call `SendInput`.
- `DebugLog` default `0`.

Restart the app after editing the file.

## Verify it works

```powershell
CaffeineForWindowsApp.exe --selftest
```

The report covers session detection and the result of a live `SendInput` test. Every keepalive logs `idle timer reset` or a warning, so the log at `%LOCALAPPDATA%\CaffeineForWindowsApp\logs\caffeine.log` tells you whether the host accepted the injection.

To prove the end-to-end behaviour, set `TimerIntervalSeconds=60`, leave the session untouched for longer than the host's idle limit, and watch it stay connected.

`--status` prints mode, session name, idle time, config path and any client windows it can see. `--once` sends a single keepalive and exits, which suits a scheduled task.

## The dials you may not control

Two host-side settings produce the same symptom, and both are worth checking before blaming the tool.

- `MaxIdleTime` under `HKLM\SOFTWARE\Policies\Microsoft\Windows NT\Terminal Services` (Intune: Session Time Limits) disconnects an active but idle session. This is the setting the keepalive defeats. If you own the host pool, setting it to `0` removes the need for any caffeine.
- `KeepAliveEnable` and `KeepAliveInterval` keep the RDP transport alive across a quiet network. They do not reset the user-input idle timer, so they solve a different problem.

Windows 365 can hibernate or shut down a Cloud PC on disconnect. The keepalive prevents the idle disconnect that triggers it.

## Troubleshooting

- No tray icon after install: read `%LOCALAPPDATA%\CaffeineForWindowsApp\logs\caffeine.log`. A missing .NET Framework 4.8 shows up as a Windows prompt at launch.
- Log says `no Windows App or Remote Desktop session window`: client mode cannot see a session. Connect first, or install inside the Cloud PC and use session mode.
- Log says `idle timer did not reset`: the injection landed and the host ignored it. Check for a security agent that filters synthetic input, and confirm the session is not locked.
- Session still drops at the same minute mark: a different policy is in force. Check the host pool RDP properties against the Intune session time limits.

## Build

```powershell
dotnet build .\CaffeineForWindowsApp.csproj -c Release
```

The project targets .NET Framework 4.8 so the exe runs without a runtime install. It builds on Linux too, using the .NET SDK and the `Microsoft.NETFramework.ReferenceAssemblies` package.

## What it does not do

- It does not keep a disconnected session alive. Nothing runs in a disconnected session, so `MaxDisconnectionTime` still applies.
- It does not override a host policy that ignores synthetic input. A few security agents do this.
- It does not touch Citrix. Keep CaffeineV2 for ICA sessions.
