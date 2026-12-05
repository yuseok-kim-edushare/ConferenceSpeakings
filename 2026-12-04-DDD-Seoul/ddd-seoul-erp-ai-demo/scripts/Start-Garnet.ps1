param(
    [string]$GarnetRepo = $env:GARNET_REPO,
    [switch]$Clone
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$requirementPath = Join-Path $root "garnet\REQUIREMENT.json"
$requirement = Get-Content -Path $requirementPath -Raw | ConvertFrom-Json
$demoDir = Join-Path $root ".demo"
$dataDir = Join-Path $demoDir "garnet-data"
$stampPath = Join-Path $demoDir "garnet.commit"
$pidPath = Join-Path $demoDir "garnet.pid"
New-Item -ItemType Directory -Force -Path $demoDir | Out-Null

function Test-GarnetPort {
    $client = New-Object System.Net.Sockets.TcpClient
    try {
        $client.Connect("127.0.0.1", [int]$requirement.port)
        return $true
    }
    catch {
        return $false
    }
    finally {
        $client.Dispose()
    }
}

function Wait-GarnetPing {
    $payload = [System.Text.Encoding]::ASCII.GetBytes("*1`r`n`$4`r`nPING`r`n")
    $deadline = (Get-Date).AddSeconds(90)
    do {
        $client = New-Object System.Net.Sockets.TcpClient
        try {
            $client.Connect("127.0.0.1", [int]$requirement.port)
            $stream = $client.GetStream()
            $stream.ReadTimeout = 2000
            $stream.Write($payload, 0, $payload.Length)
            $buffer = New-Object byte[] 32
            $read = $stream.Read($buffer, 0, $buffer.Length)
            $text = [System.Text.Encoding]::ASCII.GetString($buffer, 0, $read)
            if ($text.StartsWith("+PONG")) {
                return
            }
        }
        catch {
            # Process is still binding the port.
        }
        finally {
            $client.Dispose()
        }

        Start-Sleep -Milliseconds 500
    } while ((Get-Date) -lt $deadline)

    throw "Garnet did not answer PING on 127.0.0.1:$($requirement.port)."
}

if ([string]::IsNullOrWhiteSpace($GarnetRepo)) {
    $GarnetRepo = Join-Path (Split-Path -Parent $root) "garnet"
}

$running = $false
if (Test-Path $pidPath) {
    $existing = (Get-Content -Path $pidPath -TotalCount 1).ToString().Trim()
    if ($existing.Length -gt 0) {
        $running = $null -ne (Get-Process -Id $existing -ErrorAction SilentlyContinue)
    }
}

if ((Test-Path $stampPath) -and $running -and (Test-GarnetPort)) {
    $stamp = (Get-Content -Path $stampPath -TotalCount 1).ToString().Trim()
    if ($stamp -eq $requirement.branch) {
        Write-Host "Garnet branch $($requirement.branch) is already running on 127.0.0.1:$($requirement.port)."
        Write-Host "Stop it with scripts/Stop-Garnet.ps1 and start again to pick up newer commits on that branch."
        return
    }
}

if (Test-GarnetPort) {
    throw @"
127.0.0.1:$($requirement.port) is already in use, but it is not this demo's Garnet.
Stop the other Redis or Garnet process, then run scripts/Start-Garnet.ps1.
Required: $($requirement.repository) branch $($requirement.branch)
Pull request: $($requirement.pullRequest)
"@
}

if (-not (Test-Path (Join-Path $GarnetRepo ".git"))) {
    if (-not $Clone) {
        throw @"
Garnet checkout was not found at $GarnetRepo.
This demo requires the graceful-shutdown branch, not upstream Garnet and not Redis.

    git clone --branch $($requirement.branch) --single-branch $($requirement.repository) `"$GarnetRepo`"
    .\scripts\Start-Garnet.ps1 -GarnetRepo `"$GarnetRepo`"

Or pass -Clone to have this script clone that branch.
"@
    }

    Write-Host "Cloning $($requirement.repository) ($($requirement.branch))"
    & git clone --branch $requirement.branch --single-branch $requirement.repository $GarnetRepo
    if ($LASTEXITCODE -ne 0) {
        throw "git clone failed."
    }
}

Write-Host "Updating $($requirement.branch)"
& git -C $GarnetRepo fetch origin $requirement.branch
if ($LASTEXITCODE -ne 0) {
    throw "git fetch failed for $($requirement.branch)."
}

& git -C $GarnetRepo checkout -B $requirement.branch "origin/$($requirement.branch)"
if ($LASTEXITCODE -ne 0) {
    throw "Could not check out $($requirement.branch) in $GarnetRepo."
}

$head = (& git -C $GarnetRepo rev-parse --short=12 HEAD).Trim()

$project = Join-Path $GarnetRepo "main\GarnetServer\GarnetServer.csproj"
if (-not (Test-Path $project)) {
    throw "GarnetServer project was not found at $project."
}

Write-Host "Building GarnetServer ($($requirement.branch) @ $head)"
& dotnet build $project -c Release --nologo
if ($LASTEXITCODE -ne 0) {
    throw "GarnetServer build failed."
}

$dll = Get-ChildItem -Path (Join-Path $GarnetRepo "main\GarnetServer\bin\Release") -Filter GarnetServer.dll -Recurse |
    Sort-Object LastWriteTime -Descending |
    Select-Object -First 1
if ($null -eq $dll) {
    throw "GarnetServer.dll was not found after the build."
}

New-Item -ItemType Directory -Force -Path $dataDir | Out-Null
$arguments = @(
    $dll.FullName,
    "--port", "$($requirement.port)",
    "--bind", "$($requirement.bind)",
    "--memory", "64m",
    "--page", "1m",
    "--segment", "32m",
    "--index", "16m",
    "--aof", "true",
    "--aof-memory", "32m",
    "--aof-page-size", "4m",
    "--aof-segment-size", "32m",
    "--checkpointdir", $dataDir,
    "--shutdown-timeout", "5",
    "--data-finalization-timeout", "15"
)

Write-Host "Starting Garnet on 127.0.0.1:$($requirement.port) with AOF"
$process = Start-Process -FilePath "dotnet" -ArgumentList $arguments -WorkingDirectory $dataDir -PassThru
Set-Content -Path $pidPath -Value $process.Id
try {
    Wait-GarnetPing
}
catch {
    if (-not $process.HasExited) {
        & taskkill.exe /T /F /PID $process.Id 2>&1 | Out-Null
    }
    Remove-Item -Path $pidPath -Force -ErrorAction SilentlyContinue
    throw
}

Set-Content -Path $stampPath -Value $requirement.branch
Write-Host "Garnet is ready (PR 1825, $($requirement.branch) @ $head, AOF on)."
Write-Host "Stop it with scripts/Stop-Garnet.ps1 so the first signal can drain and commit the AOF."
