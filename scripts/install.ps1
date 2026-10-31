# Per-user install (no administrator rights): copies Buddy to %LOCALAPPDATA%\Programs\BuddyBot and adds a
# Start menu shortcut. Run from the published folder:  powershell -ExecutionPolicy Bypass -File install.ps1
param([switch]$Launch)

$ErrorActionPreference = "Stop"
$source = $PSScriptRoot
$target = Join-Path $env:LOCALAPPDATA "Programs\BuddyBot"
if (-not (Test-Path (Join-Path $source "Buddy.exe"))) { throw "Buddy.exe not found next to install.ps1" }

$runtimeOk = Test-Path (Join-Path $source "coreclr.dll")   # self-contained package
if (-not $runtimeOk) {
    try { $runtimeOk = [bool]((& dotnet --list-runtimes 2>$null) -match "Microsoft.WindowsDesktop.App 10\.") } catch { $runtimeOk = $false }
}
if (-not $runtimeOk) {
    Write-Warning "The .NET 10 Desktop Runtime was not found. Install it from https://dotnet.microsoft.com/download/dotnet/10.0 or use the self-contained package."
}

# Stop a running copy and wait until it has really exited, otherwise its files are still locked.
$running = Get-Process Buddy -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$target*" }
if ($running) {
    Write-Host "Closing the running Buddy..."
    $running | Stop-Process -Force
    $running | Wait-Process -Timeout 15 -ErrorAction SilentlyContinue
}
New-Item -ItemType Directory -Force $target | Out-Null
for ($attempt = 1; ; $attempt++) {
    try { Copy-Item (Join-Path $source "*") $target -Recurse -Force; break }
    catch [System.IO.IOException] {
        if ($attempt -ge 5) { throw "Could not replace files in $target (still in use?): $($_.Exception.Message)" }
        Start-Sleep -Seconds 2
    }
}

$programs = [Environment]::GetFolderPath("Programs")
$shell = New-Object -ComObject WScript.Shell
$lnk = $shell.CreateShortcut((Join-Path $programs "Buddy.lnk"))
$lnk.TargetPath = Join-Path $target "Buddy.exe"
$lnk.WorkingDirectory = $target
$lnk.IconLocation = (Join-Path $target "buddy.ico")
$lnk.Description = "Buddy desktop companion"
$lnk.Save()

Write-Host "Installed to $target"
Write-Host "Start menu shortcut: Buddy. Settings and memories live in $env:LOCALAPPDATA\BuddyBot."
if ($Launch) { Start-Process (Join-Path $target "Buddy.exe") }
