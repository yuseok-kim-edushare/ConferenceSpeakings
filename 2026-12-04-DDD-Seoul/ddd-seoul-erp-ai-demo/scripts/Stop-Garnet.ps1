param(
    [switch]$SignalOnly,
    [int]$TargetPid = 0
)

$ErrorActionPreference = "Stop"

function Send-GarnetBreak {
    param([int]$ProcessId)

    Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public static class DemoGarnetCtrl
{
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    public delegate bool Handler(uint ctrlType);

    public static readonly Handler Ignore = ctrlType => true;

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool AttachConsole(uint dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool FreeConsole();

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool SetConsoleCtrlHandler(Handler handler, bool add);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool GenerateConsoleCtrlEvent(uint dwCtrlEvent, uint dwProcessGroupId);
}
"@

    [DemoGarnetCtrl]::FreeConsole() | Out-Null
    if (-not [DemoGarnetCtrl]::AttachConsole([uint32]$ProcessId)) {
        return $false
    }

    [void][DemoGarnetCtrl]::SetConsoleCtrlHandler([DemoGarnetCtrl]::Ignore, $true)
    # CTRL_BREAK_EVENT = 1. Group 0 is every process on this console.
    # Ctrl+C is disabled for a new console process group; Ctrl+Break is not.
    $signaled = [DemoGarnetCtrl]::GenerateConsoleCtrlEvent(1, 0)
    return $signaled
}

if ($SignalOnly) {
    $ok = Send-GarnetBreak -ProcessId $TargetPid
    if (-not $ok) {
        exit 2
    }

    Start-Sleep -Seconds 2
    exit 0
}

$root = Split-Path -Parent $PSScriptRoot
$demoDir = Join-Path $root ".demo"
$pidPath = Join-Path $demoDir "garnet.pid"
$stampPath = Join-Path $demoDir "garnet.commit"

if (-not (Test-Path $pidPath)) {
    Write-Host "Garnet pid file is absent. Nothing to stop."
    exit 0
}

$processId = [int](Get-Content -Path $pidPath -TotalCount 1).ToString().Trim()
$process = Get-Process -Id $processId -ErrorAction SilentlyContinue
if ($null -eq $process) {
    Remove-Item -Path $pidPath, $stampPath -Force -ErrorAction SilentlyContinue
    Write-Host "Garnet process $processId is already gone."
    exit 0
}

# The signal is delivered to every process on Garnet's console, including the
# process that calls GenerateConsoleCtrlEvent. Do that in a child so this script
# can wait for the AOF commit even if the child is torn down with the console.
$child = Start-Process -FilePath "powershell.exe" -ArgumentList @(
    "-NoProfile",
    "-ExecutionPolicy", "Bypass",
    "-File", $PSCommandPath,
    "-SignalOnly",
    "-TargetPid", "$processId"
) -WindowStyle Hidden -PassThru

Write-Host "Sent Ctrl+Break to Garnet $processId. Waiting for drain and AOF commit."
$deadline = (Get-Date).AddSeconds(30)
$exited = $false
while ((Get-Date) -lt $deadline) {
    $process.Refresh()
    if ($process.HasExited) {
        $exited = $true
        break
    }

    Start-Sleep -Milliseconds 300
}

if (-not $exited) {
    if (-not $child.HasExited) {
        & taskkill.exe /T /F /PID $child.Id 2>&1 | Out-Null
    }

    throw "Garnet $processId is still running after 30 seconds. Press Ctrl+Break once in its window. A second signal skips the AOF commit."
}

Remove-Item -Path $pidPath, $stampPath -Force -ErrorAction SilentlyContinue
Write-Host "Garnet exited."
