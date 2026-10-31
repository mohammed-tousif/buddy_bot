# One-click installer used by Install-Buddy.cmd (works from a git clone or a "Download ZIP" of the repository).
#  1. Downloads the self-contained app from the latest GitHub Release (no .NET needed), verifies its SHA-256,
#     and installs it per-user.
#  2. If no release can be downloaded (offline, no release yet, or -FromSource), builds from this source folder,
#     installing the .NET 10 SDK per-user first if it is missing (asks before downloading ~300 MB).
param([switch]$FromSource, [switch]$NoLaunch)

$ErrorActionPreference = "Stop"
$ProgressPreference = "SilentlyContinue"   # Invoke-WebRequest is much faster without the progress bar
$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..")
$defaultRepo = "mohammed-tousif/buddy_bot"

function Write-Step($text) { Write-Host "`n==> $text" -ForegroundColor Cyan }

function Get-RepoSlug {
    try {
        $url = (& git -C $repoRoot config --get remote.origin.url 2>$null)
        if ($url -match "github\.com[:/](?<slug>[^/]+/[^/.]+?)(\.git)?$") { return $Matches.slug }
    } catch { }
    return $defaultRepo
}

function Install-FromRelease {
    $slug = Get-RepoSlug
    Write-Step "Looking for the latest release of $slug"
    $headers = @{ "User-Agent" = "BuddyBot-installer" }
    $release = Invoke-RestMethod -UseBasicParsing -Headers $headers "https://api.github.com/repos/$slug/releases/latest"
    $asset = $release.assets | Where-Object { $_.name -like "*win-x64-selfcontained.zip" } | Select-Object -First 1
    if (-not $asset) { throw "Release $($release.tag_name) has no self-contained package." }
    $sums = $release.assets | Where-Object { $_.name -eq "SHA256SUMS.txt" } | Select-Object -First 1

    $work = Join-Path $env:TEMP ("buddy-install-" + [guid]::NewGuid().ToString("N"))
    New-Item -ItemType Directory -Force $work | Out-Null
    $zip = Join-Path $work $asset.name
    Write-Step ("Downloading {0} ({1:0} MB)" -f $asset.name, ($asset.size / 1MB))
    Invoke-WebRequest -UseBasicParsing -Headers $headers $asset.browser_download_url -OutFile $zip

    if ($sums) {
        $sumFile = Join-Path $work "SHA256SUMS.txt"
        Invoke-WebRequest -UseBasicParsing -Headers $headers $sums.browser_download_url -OutFile $sumFile
        $expected = ((Get-Content $sumFile) | Where-Object { $_ -match [regex]::Escape($asset.name) } | Select-Object -First 1) -split "\s+" | Select-Object -First 1
        $actual = (Get-FileHash $zip -Algorithm SHA256).Hash
        if (-not $expected -or $expected.ToLower() -ne $actual.ToLower()) { throw "Checksum mismatch for $($asset.name); not installing." }
        Write-Host "Checksum verified."
    }

    $extract = Join-Path $work "app"
    Expand-Archive $zip -DestinationPath $extract
    Get-ChildItem $extract -Recurse | Unblock-File
    Run-Installer (Join-Path $extract "install.ps1")
    Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
}

function Find-Dotnet10Sdk {
    $candidates = @()
    $onPath = Get-Command dotnet -ErrorAction SilentlyContinue
    if ($onPath) { $candidates += $onPath.Source }
    $candidates += (Join-Path $env:LOCALAPPDATA "Microsoft\dotnet\dotnet.exe")
    $candidates += (Join-Path $env:ProgramFiles "dotnet\dotnet.exe")
    foreach ($c in $candidates | Select-Object -Unique) {
        if (-not (Test-Path $c)) { continue }
        $sdks = & $c --list-sdks 2>$null
        if ($sdks -match "^10\.") { return $c }
    }
    return $null
}

function Install-FromSource {
    if (-not (Test-Path (Join-Path $repoRoot "src\Buddy.App\Buddy.App.csproj"))) { throw "Source code not found next to this script." }
    $dotnet = Find-Dotnet10Sdk
    if (-not $dotnet) {
        Write-Step "The .NET 10 SDK is needed to build Buddy"
        $answer = Read-Host "Download and install it for your user only (about 300 MB, no admin)? [Y/n]"
        if ($answer -match "^[nN]") { throw "Cancelled. Install the .NET 10 SDK from https://dotnet.microsoft.com/download/dotnet/10.0 and run this again." }
        $script = Join-Path $env:TEMP "dotnet-install.ps1"
        Invoke-WebRequest -UseBasicParsing "https://dot.net/v1/dotnet-install.ps1" -OutFile $script
        & $script -Channel 10.0 -InstallDir (Join-Path $env:LOCALAPPDATA "Microsoft\dotnet") -NoPath
        $dotnet = Find-Dotnet10Sdk
        if (-not $dotnet) { throw ".NET SDK installation failed." }
    }
    $dotnetDir = Split-Path $dotnet
    $env:DOTNET_ROOT = $dotnetDir
    $env:PATH = "$dotnetDir;$env:PATH"
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = "1"
    $env:DOTNET_NOLOGO = "1"

    Write-Step "Building Buddy from source (first build downloads NuGet packages; a few minutes)"
    & (Join-Path $repoRoot "scripts\publish.ps1") -SelfContained
    if ($LASTEXITCODE -and $LASTEXITCODE -ne 0) { throw "Build failed." }
    Run-Installer (Join-Path $repoRoot "publish\Buddy\install.ps1")
}

function Run-Installer($installScript) {
    Write-Step "Installing for this Windows user"
    if ($NoLaunch) { & $installScript } else { & $installScript -Launch }
}

Write-Host "Buddy installer" -ForegroundColor Green
if ([Environment]::OSVersion.Version.Build -lt 19041) { Write-Warning "Windows 10 version 2004 or later is recommended (some features need it)." }
if (-not [Environment]::Is64BitOperatingSystem) { throw "Buddy needs 64-bit Windows." }

$installed = $false
if (-not $FromSource) {
    try { Install-FromRelease; $installed = $true }
    catch { Write-Warning "Release download didn't work: $($_.Exception.Message)"; Write-Host "Falling back to building from source..." }
}
if (-not $installed) { Install-FromSource }

Write-Host "`nDone! Buddy is in your Start menu. First time: right-click Buddy -> Settings -> paste your own Gemini API key." -ForegroundColor Green
Write-Host "Get a key at https://aistudio.google.com/apikey . Hold Ctrl+Alt+B to talk."
