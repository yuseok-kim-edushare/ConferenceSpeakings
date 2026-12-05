$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

function Wait-DemoUrl {
    param(
        [string]$Url,
        [string]$Name
    )

    $deadline = (Get-Date).AddSeconds(45)
    do {
        try {
            $response = Invoke-RestMethod -Uri $Url -TimeoutSec 2
            if ($response.status -eq "ok") {
                Write-Host "$Name is ready."
                return
            }
        }
        catch {
            # The process is still starting, or DemoERP is not ready yet.
        }

        Start-Sleep -Milliseconds 500
    } while ((Get-Date) -lt $deadline)

    throw "$Name did not become healthy at $Url. Run scripts/Reset-Demo.ps1 if DemoERP or DemoERP_Read is missing, and start SQLSERVERAGENT before native CDC."
}

function Stop-StartedProcesses {
    param($Processes)

    foreach ($proc in $Processes) {
        if ($null -ne $proc -and -not $proc.HasExited) {
            & taskkill.exe /T /F /PID $proc.Id 2>&1 | Out-Null
        }
    }
}

& (Join-Path $PSScriptRoot "Start-Garnet.ps1")

$solution = Join-Path $root "ddd-seoul-erp-ai-demo.slnx"
if (-not (Test-Path $solution)) {
    $solution = Join-Path $root "ddd-seoul-erp-ai-demo.sln"
}

Write-Host "Building $solution"
& dotnet build $solution -c Debug --nologo
if ($LASTEXITCODE -ne 0) {
    throw "Build failed."
}

$demoDir = Join-Path $root ".demo"
New-Item -ItemType Directory -Force -Path $demoDir | Out-Null
$env:ASPNETCORE_ENVIRONMENT = "Development"
$started = @()

try {
    $hostProcess = Start-Process -FilePath "dotnet" -ArgumentList @(
        "run",
        "--project", (Join-Path $root "src\Demo.WriteHost\Demo.WriteHost.csproj"),
        "--no-build",
        "--no-launch-profile",
        "--urls", "http://localhost:5100"
    ) -WorkingDirectory $root -PassThru
    $started += $hostProcess

    $cdcProcess = Start-Process -FilePath "dotnet" -ArgumentList @(
        "run",
        "--project", (Join-Path $root "src\Demo.CdcWorker\Demo.CdcWorker.csproj"),
        "--no-build",
        "--no-launch-profile",
        "--urls", "http://localhost:5300"
    ) -WorkingDirectory $root -PassThru
    $started += $cdcProcess

    $mcpProcess = Start-Process -FilePath "dotnet" -ArgumentList @(
        "run",
        "--project", (Join-Path $root "src\Demo.Mcp\Demo.Mcp.csproj"),
        "--no-build",
        "--no-launch-profile",
        "--urls", "http://localhost:5200"
    ) -WorkingDirectory $root -PassThru
    $started += $mcpProcess

    Wait-DemoUrl "http://localhost:5100/health" "Demo.WriteHost"
    Wait-DemoUrl "http://localhost:5300/health" "Demo.CdcWorker"
    Wait-DemoUrl "http://localhost:5200/health" "Demo.Mcp"
    Invoke-RestMethod -Method Post -Uri "http://localhost:5300/api/cdc/sync-now" -TimeoutSec 60 | Out-Null
    Write-Host "CDC initial load completed."

    Set-Content -Path (Join-Path $demoDir "host.pid") -Value $hostProcess.Id
    Set-Content -Path (Join-Path $demoDir "cdc.pid") -Value $cdcProcess.Id
    Set-Content -Path (Join-Path $demoDir "mcp.pid") -Value $mcpProcess.Id

    Write-Host "Write host  http://localhost:5100"
    Write-Host "CDC worker  http://localhost:5300"
    Write-Host "MCP         http://localhost:5200/mcp"
    Write-Host "Stage demo  dotnet run --project src/Demo.Client -- --scenario stage"
    Write-Host "Full check  dotnet run --project src/Demo.Client -- --scenario all --yes"
}
catch {
    Stop-StartedProcesses $started
    throw
}
