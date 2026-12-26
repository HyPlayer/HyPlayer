# Run with HyPlayer Dev in compact mode and a track loaded. Does not change tracks.
param(
    [ValidateRange(1, 100)][int]$Rounds = 5,
    [string]$OutputDirectory = "$PSScriptRoot/../../artifacts/performance/lyrics-memory"
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
$package = Get-AppxPackage -Name 48848aaaaaaccd.HyPlayer.Dev
if (!$package) { throw 'HyPlayer Dev is not installed.' }
$apps = @(Get-Process HyPlayer | Where-Object { $_.Path -eq (Join-Path $package.InstallLocation 'HyPlayer/HyPlayer.exe') })
if ($apps.Count -ne 1) { throw 'Open HyPlayer Dev before running the probe.' }
$app = $apps[0]
$root = [Windows.Automation.AutomationElement]::RootElement
$window = $root.FindFirst([Windows.Automation.TreeScope]::Children,
    [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ProcessIdProperty, $app.Id))
if (!$window) {
    # UWP windows may be hosted by ApplicationFrameHost.
    $frame = Get-Process ApplicationFrameHost | Where-Object MainWindowTitle -Like '*HyPlayer Dev*'
    if (!$frame) { throw 'Bring the Dev window to the foreground.' }
    $window = [Windows.Automation.AutomationElement]::FromHandle($frame.MainWindowHandle)
}

function Find-PlayerButton([string]$Id) {
    $button = $window.FindFirst([Windows.Automation.TreeScope]::Descendants,
        [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::AutomationIdProperty, $Id))
    if (!$button -or $button.Current.ProcessId -ne $app.Id) { throw "Missing Dev control $Id" }
    return $button
}

function Measure-PlayerMemory([int]$Round, [string]$Stage) {
    $app.Refresh()
    $gpu = Get-CimInstance Win32_PerfRawData_GPUPerformanceCounters_GPUProcessMemory -Filter "Name like 'pid_$($app.Id)[_]%'"
    [pscustomobject]@{
        Time = [DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds()
        Version = $package.Version
        Process = $app.Id
        Round = $Round
        Stage = $Stage
        PrivateMiB = $app.PrivateMemorySize64 / 1MB
        WorkingSetMiB = $app.WorkingSet64 / 1MB
        Threads = $app.Threads.Count
        Handles = $app.HandleCount
        DedicatedMiB = if ($gpu) { ($gpu.DedicatedUsage | Measure-Object -Sum).Sum / 1MB }
        SharedMiB = if ($gpu) { ($gpu.SharedUsage | Measure-Object -Sum).Sum / 1MB }
        CpuSeconds = $app.TotalProcessorTime.TotalSeconds
    } | Export-Csv -Path $outputFile -Append
}

New-Item -ItemType Directory -Force $OutputDirectory | Out-Null
$outputFile = Join-Path $OutputDirectory "lyrics-$($app.Id)-$(Get-Date -Format yyyyMMdd-HHmmss).csv"
$invoke = [Windows.Automation.InvokePattern]::Pattern
Measure-PlayerMemory 0 Start
foreach ($round in 1..$Rounds) {
    (Find-PlayerButton ButtonExpand).GetCurrentPattern($invoke).Invoke()
    Start-Sleep -Seconds 3
    $collapse = Find-PlayerButton ButtonCollapse
    Measure-PlayerMemory $round Expanded
    $collapse.GetCurrentPattern($invoke).Invoke()
    $collapse = $null
    Start-Sleep -Seconds 3
    $null = Find-PlayerButton ButtonExpand
    Measure-PlayerMemory $round Closed
    Start-Sleep -Seconds 3
    Measure-PlayerMemory $round Settled
}
Write-Output $outputFile
