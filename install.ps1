#Requires -Version 5.1
<#
.SYNOPSIS
    Installs Caffeine for Windows App so it starts with the session.

.DESCRIPTION
    Per-user install (default): copies the app to %LOCALAPPDATA%\Programs and adds a
    Startup shortcut. No administrator rights needed.

    Machine install (-Machine): copies the app to Program Files and writes an HKLM Run
    entry, so every user who signs in to the host gets the keepalive. Run elevated, and
    use this shape for Intune or any multi-session host pool.

.PARAMETER Uninstall
    Stops the app and removes the shortcut, Run entry, scheduled task and program folder.

.PARAMETER Machine
    Install for all users. Requires an elevated session.

.PARAMETER Task
    Use a per-user scheduled task instead of the Startup folder. Ignored with -Machine.

.PARAMETER NoStart
    Copy and register the app without launching it now.

.EXAMPLE
    .\install.ps1
    Per-user install, starts immediately.

.EXAMPLE
    .\install.ps1 -Machine
    All-users install on a session host. Run from an elevated prompt.
#>
[CmdletBinding()]
param(
    [switch]$Uninstall,
    [switch]$Machine,
    [switch]$Task,
    [switch]$NoStart
)

$ErrorActionPreference = 'Stop'
$AppName = 'CaffeineForWindowsApp'
$ExeName = "$AppName.exe"
$Source = $PSScriptRoot

function Test-Admin {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = New-Object Security.Principal.WindowsPrincipal($identity)
    return $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

if ($Machine -and -not (Test-Admin)) {
    throw 'A machine install writes to Program Files and HKLM. Re-run from an elevated prompt, or drop -Machine.'
}

$target = if ($Machine) {
    Join-Path $env:ProgramFiles $AppName
} else {
    Join-Path $env:LOCALAPPDATA "Programs\$AppName"
}

$startupLink = Join-Path ([Environment]::GetFolderPath('Startup')) "$AppName.lnk"
$runKey = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Run'
$taskName = $AppName

function Remove-Shortcut {
    if (Test-Path $startupLink) {
        Remove-Item $startupLink -Force
        Write-Host "Removed startup shortcut: $startupLink"
    }
}

function Remove-RunEntry {
    if (Get-ItemProperty -Path $runKey -Name $AppName -ErrorAction SilentlyContinue) {
        Remove-ItemProperty -Path $runKey -Name $AppName -Force
        Write-Host "Removed HKLM Run entry: $AppName"
    }
}

function Remove-Task {
    if (Get-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue) {
        Unregister-ScheduledTask -TaskName $taskName -Confirm:$false
        Write-Host "Removed scheduled task: $taskName"
    }
}

function Stop-App {
    Get-Process -Name $AppName -ErrorAction SilentlyContinue | ForEach-Object {
        $_.CloseMainWindow() | Out-Null
        Start-Sleep -Milliseconds 300
        if (-not $_.HasExited) { $_.Kill() }
        Write-Host "Stopped process $($_.Id)"
    }
}

if ($Uninstall) {
    Stop-App
    Remove-Shortcut
    Remove-RunEntry
    Remove-Task
    if (Test-Path $target) {
        Remove-Item $target -Recurse -Force
        Write-Host "Removed $target"
    }
    Write-Host 'Uninstalled. Logs stay in %LOCALAPPDATA%\CaffeineForWindowsApp\logs.'
    return
}

if (-not (Test-Path (Join-Path $Source $ExeName))) {
    throw "Cannot find $ExeName next to install.ps1. Extract the whole zip first."
}

Stop-App
New-Item -ItemType Directory -Path $target -Force | Out-Null

Copy-Item (Join-Path $Source $ExeName) (Join-Path $target $ExeName) -Force
foreach ($extra in @('README.md', 'CaffeineForWindowsApp.ini')) {
    $from = Join-Path $Source $extra
    if (Test-Path $from) {
        $to = Join-Path $target $extra
        if ($extra -eq 'CaffeineForWindowsApp.ini' -and $Machine) {
            # A machine install leaves config per user, in %LOCALAPPDATA%, so each user
            # can tune the interval without writing to Program Files.
            continue
        }
        if ($extra -eq 'CaffeineForWindowsApp.ini' -and (Test-Path $to)) {
            Write-Host "Kept existing config: $to"
        } else {
            Copy-Item $from $to -Force
        }
    }
}
Write-Host "Installed to $target"

# Files downloaded inside a zip carry the mark of the web, and SmartScreen reacts
# to it on first launch with a consent prompt that shows up as "canceled by the
# user" when dismissed. Clearing the mark lets the installed copy start quietly.
try
{
    Get-ChildItem $target -File | ForEach-Object { Unblock-File -LiteralPath $_.FullName -ErrorAction SilentlyContinue }
}
catch
{
}

if ($Machine) {
    $exePath = Join-Path $target $ExeName
    New-ItemProperty -Path $runKey -Name $AppName -Value "`"$exePath`"" -PropertyType String -Force | Out-Null
    Write-Host "Registered HKLM Run entry for all users: $exePath"
} elseif ($Task) {
    $exePath = Join-Path $target $ExeName
    $action = New-ScheduledTaskAction -Execute $exePath
    $trigger = New-ScheduledTaskTrigger -AtLogOn -User $env:USERNAME
    $trigger.Delay = 'PT30S'
    $settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -StartWhenAvailable
    Register-ScheduledTask -TaskName $taskName -Action $action -Trigger $trigger -Settings $settings -Force | Out-Null
    Write-Host "Registered scheduled task at logon: $taskName"
} else {
    $ws = New-Object -ComObject WScript.Shell
    $shortcut = $ws.CreateShortcut($startupLink)
    $shortcut.TargetPath = Join-Path $target $ExeName
    $shortcut.WorkingDirectory = $target
    $shortcut.IconLocation = "$(Join-Path $target $ExeName),0"
    $shortcut.Description = 'Keeps Azure Virtual Desktop and Windows 365 sessions from idling out'
    $shortcut.Save()
    Write-Host "Added startup shortcut: $startupLink"
}

if (-not $NoStart) {
    try
    {
        Start-Process -FilePath (Join-Path $target $ExeName) -WorkingDirectory $target
        Write-Host 'Started. Look for the amber coffee cup in the notification area.'
    }
    catch
    {
        Write-Host 'Installed, but the launch was blocked by a security prompt (SmartScreen or antivirus).'
        Write-Host "Start it once by hand: & '$(Join-Path $target $ExeName)'"
        Write-Host 'If Windows asks, choose More info, then Run anyway. After the first run it starts from the Startup shortcut.'
    }
}

Write-Host ''
Write-Host "Verify with: & '$(Join-Path $target $ExeName)' --selftest"
