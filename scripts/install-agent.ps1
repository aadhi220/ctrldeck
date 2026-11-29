<#
.SYNOPSIS
  Installs (or removes) the CtrlDeck PC agent for the current user.

.DESCRIPTION
  Publishes src/CtrlDeck.Agent self-contained single-file (win-x64) to %LOCALAPPDATA%\CtrlDeck\bin,
  stops a running agent first, creates %LOCALAPPDATA%\CtrlDeck\agent.json if it is missing and
  registers the Task Scheduler task "CtrlDeck Agent": at logon of the current user, run level
  Limited (not elevated, so SendInput reaches normal apps), restarted on failure. Then starts it.

.PARAMETER Token
  Hub token written into a NEW agent.json (an existing agent.json is never overwritten).

.PARAMETER HubUrl
  Hub WebSocket URL for a new agent.json, e.g. ws://my-phone:7700/ws/agent (Tailscale name).

.PARAMETER InstallDir
  Portable install folder (exe, agent.json and logs together). Default: %LOCALAPPDATA%\CtrlDeck.

.PARAMETER Uninstall
  Stops the agent and removes the scheduled task (leaves agent.json, logs and binaries).

.EXAMPLE
  ./scripts/install-agent.ps1 -HubUrl ws://my-phone:7700/ws/agent -Token 0123abcd...
.EXAMPLE
  ./scripts/install-agent.ps1 -InstallDir D:\CtrlDeck -HubUrl ws://my-phone:7700/ws/agent -Token 0123abcd...
.EXAMPLE
  ./scripts/install-agent.ps1 -Uninstall
#>
[CmdletBinding()]
param(
    [string]$Token = '',
    # The hub's WebSocket URL, e.g. ws://<phone tailscale name>:7700/ws/agent
    [string]$HubUrl = '',
    # Portable install: exe, agent.json and logs all live in this folder (agent.json next to
    # the exe switches the agent to portable mode). Empty = %LOCALAPPDATA%\CtrlDeck.
    [string]$InstallDir = '',
    [switch]$Uninstall
)

$ErrorActionPreference = 'Stop'
$TaskName = 'CtrlDeck Agent'
if ($InstallDir) {
    $DataDir = $InstallDir
    $BinDir = $InstallDir
} else {
    $DataDir = Join-Path $env:LOCALAPPDATA 'CtrlDeck'
    $BinDir = Join-Path $DataDir 'bin'
}
$Exe = Join-Path $BinDir 'CtrlDeck.Agent.exe'
$Settings = Join-Path $DataDir 'agent.json'
$RepoRoot = Split-Path -Parent $PSScriptRoot
$Project = Join-Path $RepoRoot 'src\CtrlDeck.Agent\CtrlDeck.Agent.csproj'

function Stop-Agent {
    if (Get-ScheduledTask -TaskName $TaskName -ErrorAction SilentlyContinue) {
        Stop-ScheduledTask -TaskName $TaskName -ErrorAction SilentlyContinue
    }
    $procs = Get-Process -Name 'CtrlDeck.Agent' -ErrorAction SilentlyContinue
    foreach ($p in $procs) {
        Write-Host "Stopping CtrlDeck.Agent (pid $($p.Id))"
        $p.CloseMainWindow() | Out-Null
        if (-not $p.WaitForExit(3000)) { Stop-Process -Id $p.Id -Force }
    }
}

if ($Uninstall) {
    Stop-Agent
    if (Get-ScheduledTask -TaskName $TaskName -ErrorAction SilentlyContinue) {
        Unregister-ScheduledTask -TaskName $TaskName -Confirm:$false
        Write-Host "Removed scheduled task '$TaskName'."
    } else {
        Write-Host "Scheduled task '$TaskName' not found."
    }
    Write-Host "Left in place: $DataDir (settings, logs, binaries)."
    return
}

# make sure dotnet is on PATH in a fresh shell
$env:Path = [Environment]::GetEnvironmentVariable('Path', 'Machine') + ';' + [Environment]::GetEnvironmentVariable('Path', 'User')

Stop-Agent

Write-Host "Publishing agent to $BinDir"
New-Item -ItemType Directory -Force -Path $BinDir | Out-Null
dotnet publish $Project -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o $BinDir
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed ($LASTEXITCODE)" }
if (-not (Test-Path $Exe)) { throw "publish did not produce $Exe" }

# Your own layout lives in config\deck.json (not tracked by git); start it from the example.
$DeckConfig = Join-Path $RepoRoot 'config\deck.json'
if (-not (Test-Path $DeckConfig)) {
    Copy-Item (Join-Path $RepoRoot 'config\deck.example.json') $DeckConfig
    Write-Host "Created $DeckConfig from deck.example.json"
}

if (-not (Test-Path $Settings)) {
    $cfg = [ordered]@{
        hubUrl     = $HubUrl
        token      = $Token
        configPath = $DeckConfig
    }
    $cfg | ConvertTo-Json | Set-Content -Path $Settings -Encoding UTF8
    Write-Host "Created $Settings"
    if (-not $Token -or -not $HubUrl) { Write-Warning "-Token or -HubUrl missing: the agent shows 'not configured' until you set hubUrl and token in $Settings." }
} elseif ($Token) {
    Write-Warning "$Settings already exists; -Token was ignored (edit the file to change it)."
}

$user = [System.Security.Principal.WindowsIdentity]::GetCurrent().Name
$action = New-ScheduledTaskAction -Execute $Exe -WorkingDirectory $BinDir
$trigger = New-ScheduledTaskTrigger -AtLogOn -User $user
$principal = New-ScheduledTaskPrincipal -UserId $user -LogonType Interactive -RunLevel Limited
$settingsSet = New-ScheduledTaskSettingsSet `
    -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries `
    -ExecutionTimeLimit ([TimeSpan]::Zero) `
    -RestartCount 999 -RestartInterval (New-TimeSpan -Minutes 1) `
    -StartWhenAvailable -MultipleInstances IgnoreNew
Register-ScheduledTask -TaskName $TaskName -Action $action -Trigger $trigger -Principal $principal -Settings $settingsSet `
    -Description 'CtrlDeck PC agent (tray): connects to the CtrlDeck hub.' -Force | Out-Null
Write-Host "Registered scheduled task '$TaskName' (at logon, $user, not elevated, restart on failure)."

Start-Sleep -Seconds 2   # let the freshly published exe settle before the task launches it
Start-ScheduledTask -TaskName $TaskName
Write-Host "Started. Logs: $(Join-Path $DataDir 'logs')"
