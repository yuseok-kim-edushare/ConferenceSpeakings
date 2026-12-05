param(
    [string]$Server = "localhost",
    [string]$WriteHostUrl = "http://localhost:5100",
    [string]$CdcWorkerUrl = "http://localhost:5300"
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot

if ($Server -match '(?i)localdb') {
    throw "Native CDC requires SQL Server Developer, Standard, or Enterprise on localhost. LocalDB cannot host it."
}

function Test-LocalDefaultInstance {
    param([string]$Name)
    return $Name -match '^(?i)(localhost|local|\.|127\.0\.0\.1)(\\MSSQLSERVER)?$'
}

function Ensure-SqlAgent {
    $agent = Get-Service -Name "SQLSERVERAGENT" -ErrorAction SilentlyContinue
    if ($null -eq $agent) {
        throw "SQLSERVERAGENT was not found. Native CDC needs the default SQL Server instance and SQL Server Agent."
    }

    if ($agent.Status -eq "Running") {
        Write-Host "SQLSERVERAGENT is running."
        return
    }

    Write-Host "Starting SQLSERVERAGENT"
    try {
        Start-Service -Name "SQLSERVERAGENT" -ErrorAction Stop
        $agent.WaitForStatus("Running", (New-TimeSpan -Seconds 30))
        Write-Host "SQLSERVERAGENT is running."
    }
    catch {
        throw @"
SQLSERVERAGENT is $($agent.Status) and could not be started.
Native CDC capture jobs do not run while SQL Server Agent is stopped.
Start it from an elevated PowerShell window:

    Start-Service SQLSERVERAGENT

Then run scripts/Reset-Demo.ps1 again.
$($_.Exception.Message)
"@
    }
}

if (Test-LocalDefaultInstance $Server) {
    Ensure-SqlAgent
}
else {
    Write-Host "Skipping the local SQLSERVERAGENT check for server $Server. The capture job still has to be running there."
}

$sqlcmd = Get-Command sqlcmd -ErrorAction Stop

function Invoke-DemoSql {
    param([string]$File)
    Write-Host "sqlcmd $File"
    & $sqlcmd.Source -S $Server -E -b -C -I -f 65001 -i $File
    if ($LASTEXITCODE -ne 0) {
        throw "sqlcmd failed for $File (exit $LASTEXITCODE)"
    }
}

Invoke-DemoSql (Join-Path $root "sql\01_create_database.sql")
Invoke-DemoSql (Join-Path $root "sql\02_schema.sql")
Invoke-DemoSql (Join-Path $root "sql\03_seed.sql")
Invoke-DemoSql (Join-Path $root "sql\04_enable_cdc.sql")
Invoke-DemoSql (Join-Path $root "sql\05_create_read_database.sql")
Invoke-DemoSql (Join-Path $root "sql\06_read_schema.sql")

try {
    Invoke-RestMethod -Method Post -Uri "$WriteHostUrl/api/demo/reset-state" -TimeoutSec 3 | Out-Null
    Write-Host "Cleared Garnet session state (drafts, confirmation tokens, request-id ledger)."
}
catch {
    Write-Host "Write host is not running; Garnet keys were left in place. Start the demo and reset again to clear them."
}

$cdcReady = $false
try {
    $health = Invoke-RestMethod -Uri "$CdcWorkerUrl/health" -TimeoutSec 3
    $cdcReady = $health.status -eq "ok"
}
catch {
    $cdcReady = $false
}

if ($cdcReady) {
    Invoke-RestMethod -Method Post -Uri "$CdcWorkerUrl/api/cdc/sync-now" -TimeoutSec 60 | Out-Null
    Write-Host "CDC initial load completed."
}
else {
    Write-Host "CDC worker is not running; initial load runs when Demo.CdcWorker starts."
}

Write-Host "---- verify ----"
& $sqlcmd.Source -S $Server -E -b -C -I -f 65001 -i (Join-Path $root "sql\07_verify.sql") -W
if ($LASTEXITCODE -ne 0) {
    throw "verify query failed (exit $LASTEXITCODE)"
}

Write-Host "DemoERP and DemoERP_Read are ready."
