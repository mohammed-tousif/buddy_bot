# Measures startup, idle and active resource use of a built Buddy.exe.
#   powershell -File scripts/measure-perf.ps1 -Exe publish\Buddy\Buddy.exe [-IdleSeconds 60] [-Simulated] [-Repeat 25]
# Private bytes = memory committed only to this process (the main target); working set = resident pages incl. shared DLLs.
# GPU memory comes from the "GPU Process Memory" performance counters (dedicated + shared), when available.
param(
    [string]$Exe = (Join-Path $PSScriptRoot "..\publish\Buddy\Buddy.exe"),
    [int]$IdleSeconds = 60,
    [switch]$Simulated,
    [int]$Repeat = 25,
    [string]$Text = "Hello there|What can you do?"
)

$ErrorActionPreference = "Stop"
$data = Join-Path $env:TEMP ("buddy-perf-" + (Get-Date -Format "yyyyMMdd-HHmmss"))
New-Item -ItemType Directory -Force $data | Out-Null
$settings = @{ SimulatedMode = [bool]$Simulated; IdleDisconnectSeconds = 15 } | ConvertTo-Json
Set-Content -Path (Join-Path $data "settings.json") -Value $settings -Encoding UTF8
$env:BUDDY_DATA_DIR = $data
$log = Join-Path $data "logs\buddy.log"
$cores = [Environment]::ProcessorCount

function Sample($proc) {
    $proc.Refresh()
    $gpu = $null
    try {
        $c = Get-Counter -Counter "\GPU Process Memory(pid_$($proc.Id)_*)\Dedicated Usage", "\GPU Process Memory(pid_$($proc.Id)_*)\Shared Usage" -ErrorAction Stop
        $gpu = ($c.CounterSamples | Measure-Object CookedValue -Sum).Sum / 1MB
    } catch { }
    [pscustomobject]@{ Cpu = $proc.TotalProcessorTime; PrivateMB = $proc.PrivateMemorySize64 / 1MB; WorkingSetMB = $proc.WorkingSet64 / 1MB; GpuMB = $gpu }
}

function Measure-Window($proc, [int]$seconds) {
    $start = Sample $proc; $t0 = Get-Date; $samples = @()
    for ($i = 0; $i -lt $seconds; $i++) { Start-Sleep -Seconds 1; $samples += Sample $proc }
    $end = $samples[-1]; $elapsed = ((Get-Date) - $t0).TotalSeconds
    [pscustomobject]@{
        AvgCpuPercent = [math]::Round(($end.Cpu - $start.Cpu).TotalSeconds / $elapsed / $cores * 100, 3)
        PrivateMB_avg = [math]::Round(($samples | Measure-Object PrivateMB -Average).Average, 1)
        PrivateMB_max = [math]::Round(($samples | Measure-Object PrivateMB -Maximum).Maximum, 1)
        WorkingSetMB_avg = [math]::Round(($samples | Measure-Object WorkingSetMB -Average).Average, 1)
        GpuMB_avg = if ($samples[0].GpuMB -ne $null) { [math]::Round(($samples | Measure-Object GpuMB -Average).Average, 1) } else { "n/a" }
    }
}

Write-Host "== Startup and idle ($IdleSeconds s) =="
$p = Start-Process -FilePath $Exe -PassThru
for ($i = 0; $i -lt 100 -and -not (Test-Path $log -PathType Leaf -ErrorAction SilentlyContinue); $i++) { Start-Sleep -Milliseconds 100 }
for ($i = 0; $i -lt 100 -and -not ((Get-Content $log -ErrorAction SilentlyContinue) -match "Services ready"); $i++) { Start-Sleep -Milliseconds 100 }
Get-Content $log | Select-String "Startup:|Services ready" | ForEach-Object { "  " + $_.Line.Substring(24) }
Start-Sleep -Seconds 5   # let startup work settle
$idle = Measure-Window $p $IdleSeconds
$idle | Format-List | Out-String | Write-Host
Stop-Process -Id $p.Id -Force; Start-Sleep -Milliseconds 800

Write-Host "== Active conversation, then $Repeat repeated sessions (simulated=$Simulated) =="
Remove-Item $log -ErrorAction SilentlyContinue
$p = Start-Process -FilePath $Exe -ArgumentList @("--perf-text", "`"$Text`"", "--perf-repeat", $Repeat) -PassThru
$peak = 0; $cpu0 = $null; $t0 = Get-Date
while (-not ((Get-Content $log -ErrorAction SilentlyContinue) -match "perf: finished")) {
    Start-Sleep -Milliseconds 500
    $s = Sample $p; if ($cpu0 -eq $null) { $cpu0 = $s.Cpu }
    if ($s.PrivateMB -gt $peak) { $peak = $s.PrivateMB }
    if (((Get-Date) - $t0).TotalMinutes -gt 20) { Write-Host "timeout"; break }
}
$s = Sample $p
$activeCpu = [math]::Round(($s.Cpu - $cpu0).TotalSeconds / ((Get-Date) - $t0).TotalSeconds / $cores * 100, 2)
$turns = Get-Content $log | Select-String "perf: turn done|perf: finished"
Write-Host ("  peak private during conversation: {0:0.0} MB; avg CPU during conversation: {1}%" -f $peak, $activeCpu)
Write-Host "  first turn:  $(($turns | Select-Object -First 1).Line.Substring(24))"
Write-Host "  last turn:   $(($turns | Select-Object -Last 2 | Select-Object -First 1).Line.Substring(24))"
Write-Host "  after GC:    $(($turns | Select-Object -Last 1).Line.Substring(24))"
Write-Host "== 30 s idle after the sessions =="
$after = Measure-Window $p 30
$after | Format-List | Out-String | Write-Host
Stop-Process -Id $p.Id -Force
Write-Host "Logs: $log"
