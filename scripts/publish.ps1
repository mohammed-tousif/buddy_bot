# Builds a release package.
#   powershell -File scripts/publish.ps1                 # framework-dependent (needs .NET 10 Desktop Runtime), ~5 MB
#   powershell -File scripts/publish.ps1 -SelfContained  # bundles the runtime, no prerequisites, larger
param([switch]$SelfContained)

$ErrorActionPreference = "Stop"
$root = Resolve-Path (Join-Path $PSScriptRoot "..")
$out = Join-Path $root "publish\Buddy"
if (Test-Path $out) { Remove-Item $out -Recurse -Force }
$sc = if ($SelfContained) { "true" } else { "false" }
dotnet publish (Join-Path $root "src\Buddy.App\Buddy.App.csproj") -c Release -r win-x64 --self-contained $sc `
    -p:PublishReadyToRun=true -p:DebugType=none -p:SatelliteResourceLanguages=en -o $out
if ($LASTEXITCODE -ne 0) { throw "publish failed" }
Copy-Item (Join-Path $PSScriptRoot "install.ps1"), (Join-Path $PSScriptRoot "uninstall.ps1") $out
$size = (Get-ChildItem $out -Recurse | Measure-Object Length -Sum).Sum / 1MB
Write-Host ("Published to {0} ({1:0.0} MB, self-contained={2})" -f $out, $size, $sc)

$version = ([xml](Get-Content (Join-Path $root "Directory.Build.props"))).Project.PropertyGroup.Version
$zip = Join-Path $root ("publish\BuddyBot-$version-win-x64" + $(if ($SelfContained) { "-selfcontained" } else { "" }) + ".zip")
if (Test-Path $zip) { Remove-Item $zip }
Compress-Archive -Path (Join-Path $out "*") -DestinationPath $zip
Write-Host "Zip: $zip"
