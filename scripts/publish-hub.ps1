# Builds the deck UI and publishes the hub for the phone (linux-arm64, self-contained single file).
# Output: artifacts/hub/CtrlDeck.Hub + artifacts/hub/wwwroot/ (the UI). Copy the folder to /opt/ctrldeck-hub.
#   pwsh scripts/publish-hub.ps1
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$out = Join-Path $root 'artifacts/hub'

# make sure dotnet/npm from a fresh install are on PATH
$env:Path = [Environment]::GetEnvironmentVariable('Path', 'Machine') + ';' + [Environment]::GetEnvironmentVariable('Path', 'User')

function Invoke-Step([string]$what, [scriptblock]$cmd) {
    Write-Host "==> $what" -ForegroundColor Cyan
    & $cmd
    if ($LASTEXITCODE -ne 0) { throw "$what failed (exit $LASTEXITCODE)" }
}

Push-Location $root
try {
    Invoke-Step 'regenerate ui/src/lib/protocol.ts' { dotnet run --project tools/CtrlDeck.TsGen -c Release -- ui/src/lib/protocol.ts }

    Push-Location (Join-Path $root 'ui')
    try {
        Invoke-Step 'npm ci' { npm ci --no-audit --no-fund }
        Invoke-Step 'npm run build' { npm run build }
    }
    finally { Pop-Location }

    if (Test-Path $out) { Remove-Item -Recurse -Force $out }
    Invoke-Step 'dotnet publish hub (linux-arm64)' {
        dotnet publish src/CtrlDeck.Hub/CtrlDeck.Hub.csproj -c Release -r linux-arm64 --self-contained `
            -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none -o $out
    }

    $www = Join-Path $out 'wwwroot'
    if (Test-Path $www) { Remove-Item -Recurse -Force $www }
    Copy-Item -Recurse (Join-Path $root 'ui/dist') $www

    foreach ($f in @('CtrlDeck.Hub', 'wwwroot/index.html')) {
        if (-not (Test-Path (Join-Path $out $f))) { throw "missing $f in $out" }
    }
    Write-Host "==> done: $out" -ForegroundColor Green
}
finally { Pop-Location }
