# Removes the per-user install. Memories/settings are kept unless -RemoveData is given; the API key is kept unless -RemoveKey.
param([switch]$RemoveData, [switch]$RemoveKey)

$target = Join-Path $env:LOCALAPPDATA "Programs\BuddyBot"
$running = Get-Process Buddy -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$target*" }
if ($running) { $running | Stop-Process -Force; $running | Wait-Process -Timeout 15 -ErrorAction SilentlyContinue }
Remove-Item (Join-Path ([Environment]::GetFolderPath("Programs")) "Buddy.lnk") -ErrorAction SilentlyContinue
Remove-ItemProperty -Path "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run" -Name "BuddyBot" -ErrorAction SilentlyContinue
if (Test-Path $target) { Remove-Item $target -Recurse -Force }
if ($RemoveData) { Remove-Item (Join-Path $env:LOCALAPPDATA "BuddyBot") -Recurse -Force -ErrorAction SilentlyContinue; Write-Host "Removed memories and settings." }
if ($RemoveKey) { cmdkey /delete:BuddyBot:GeminiApiKey | Out-Null; Write-Host "Removed the saved API key." }
Write-Host "Buddy uninstalled."
