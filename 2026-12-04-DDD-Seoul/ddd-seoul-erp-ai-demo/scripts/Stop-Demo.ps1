$ErrorActionPreference = "Continue"
$root = Split-Path -Parent $PSScriptRoot
$demoDir = Join-Path $root ".demo"

foreach ($name in @("host.pid", "cdc.pid", "mcp.pid")) {
    $path = Join-Path $demoDir $name
    if (-not (Test-Path $path)) {
        continue
    }

    $processId = (Get-Content -Path $path -TotalCount 1).ToString().Trim()
    if ($processId.Length -gt 0) {
        & taskkill.exe /T /F /PID $processId 2>&1 | Out-Null
    }

    Remove-Item -Path $path -Force -ErrorAction SilentlyContinue
}

Write-Host "Demo processes stopped."
