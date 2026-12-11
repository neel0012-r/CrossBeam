param(
    [string]$DotnetPath = "C:\Users\Admin\AppData\Local\Microsoft\dotnet\dotnet.exe",
    [string]$CscPath = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe",
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"
$Root = $PSScriptRoot
$PublishRoot = Join-Path $Root "publish"
$WorkerStage = Join-Path $PublishRoot "_worker"
$PatchStage = Join-Path $PublishRoot "_patch"
$AppStage = Join-Path $PublishRoot "app"
$FullZipPath = Join-Path $PublishRoot "CrossBeam-win-x64.zip"
$FullShaPath = Join-Path $PublishRoot "CrossBeam-win-x64.zip.sha256"
$PatchZipPath = Join-Path $PublishRoot "CrossBeam-app.zip"
$PatchShaPath = Join-Path $PublishRoot "CrossBeam-app.zip.sha256"
$SetupExe = Join-Path $PublishRoot "CrossBeamSetup.exe"
$RuntimeId = "net10.0-wasdk2.3.1"

# Read authoritative app version from CrossBeamSettings.cs
$SettingsCs = Get-Content -Raw (Join-Path $Root "src\CrossBeam.Core\Models\CrossBeamSettings.cs")
$AppVersion = "1.0.0"
if ($SettingsCs -match 'AppVersion\s*=\s*"([^"]+)"') { $AppVersion = $Matches[1] }
$ReleaseTag = "v$AppVersion"

Write-Host "==> Cleaning previous publish output..." -ForegroundColor Cyan
foreach ($dir in @($WorkerStage, $PatchStage, $AppStage)) {
    if (Test-Path $dir) { Remove-Item -Recurse -Force $dir }
}
New-Item -ItemType Directory -Force -Path $PublishRoot | Out-Null

Write-Host "==> Restoring & testing CrossBeam solution..." -ForegroundColor Cyan
& $DotnetPath test (Join-Path $Root "tests\CrossBeam.Tests\CrossBeam.Tests.csproj") -p:Platform=x64 -c $Configuration
if ($LASTEXITCODE -ne 0) { throw "Tests failed." }

Write-Host "==> Publishing CrossBeam.Worker (self-contained win-x64)..." -ForegroundColor Cyan
& $DotnetPath publish (Join-Path $Root "src\CrossBeam.Worker\CrossBeam.Worker.csproj") `
    -c $Configuration -p:Platform=x64 -r win-x64 --self-contained true -o $WorkerStage
if ($LASTEXITCODE -ne 0) { throw "Worker publish failed." }

Write-Host "==> Publishing CrossBeam.UI (self-contained win-x64)..." -ForegroundColor Cyan
& $DotnetPath publish (Join-Path $Root "src\CrossBeam.UI\CrossBeam.UI.csproj") `
    -c $Configuration -p:Platform=x64 -r win-x64 --self-contained true -o $AppStage
if ($LASTEXITCODE -ne 0) { throw "UI publish failed." }

Write-Host "==> Merging Worker & UI into unified release folder..." -ForegroundColor Cyan
Copy-Item -Path (Join-Path $WorkerStage "*") -Destination $AppStage -Force -Recurse
& $DotnetPath publish (Join-Path $Root "src\CrossBeam.UI\CrossBeam.UI.csproj") `
    -c $Configuration -p:Platform=x64 -r win-x64 --self-contained true --no-restore -o $AppStage | Out-Null

# Strip debug PDBs & stamp runtime fingerprint for delta updates
Get-ChildItem -Path $AppStage -Filter "*.pdb" -Recurse | Remove-Item -Force -ErrorAction SilentlyContinue
[System.IO.File]::WriteAllText((Join-Path $AppStage ".runtime-id"), $RuntimeId, (New-Object System.Text.UTF8Encoding($false)))

Write-Host "==> Creating full archive $FullZipPath..." -ForegroundColor Cyan
if (Test-Path $FullZipPath) { Remove-Item -Force $FullZipPath }
Compress-Archive -Path (Join-Path $AppStage "*") -DestinationPath $FullZipPath -CompressionLevel Optimal
$fullHash = (Get-FileHash -Path $FullZipPath -Algorithm SHA256).Hash.ToLowerInvariant()
"$fullHash  CrossBeam-win-x64.zip" | Out-File -FilePath $FullShaPath -Encoding ascii

Write-Host "==> Creating lightweight delta patch $PatchZipPath..." -ForegroundColor Cyan
New-Item -ItemType Directory -Force -Path $PatchStage | Out-Null
Get-ChildItem -Path $AppStage -File | Where-Object {
    $_.Name -like "CrossBeam*" -or $_.Name -in @("app.ico", "tray.ico", ".runtime-id")
} | ForEach-Object {
    Copy-Item -Path $_.FullName -Destination (Join-Path $PatchStage $_.Name) -Force
}
$assetsSrc = Join-Path $AppStage "Assets"
if (Test-Path $assetsSrc) {
    Copy-Item -Path $assetsSrc -Destination (Join-Path $PatchStage "Assets") -Recurse -Force
}

if (Test-Path $PatchZipPath) { Remove-Item -Force $PatchZipPath }
Compress-Archive -Path (Join-Path $PatchStage "*") -DestinationPath $PatchZipPath -CompressionLevel Optimal
$patchHash = (Get-FileHash -Path $PatchZipPath -Algorithm SHA256).Hash.ToLowerInvariant()
"$patchHash  CrossBeam-app.zip" | Out-File -FilePath $PatchShaPath -Encoding ascii

Write-Host "==> Compiling slim dark-emerald online installer CrossBeamSetup.exe..." -ForegroundColor Cyan
if (-not (Test-Path $CscPath)) { throw "csc.exe not found at $CscPath" }

$WpfDir = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\WPF"
$IconPath = Join-Path $Root "assets\CrossBeam.ico"
$SetupSrc = Join-Path $Root "installer\CrossBeamSetup.cs"
$CscArgs = @(
    "/nologo",
    "/optimize+",
    "/target:winexe",
    "/platform:x64",
    "/win32icon:$IconPath",
    "/out:$SetupExe",
    "/r:System.dll",
    "/r:System.Core.dll",
    "/r:System.Drawing.dll",
    "/r:System.Net.Http.dll",
    "/r:System.IO.Compression.dll",
    "/r:System.IO.Compression.FileSystem.dll",
    "/r:System.Web.Extensions.dll",
    "/r:System.Windows.Forms.dll",
    "/r:System.Xaml.dll",
    "/r:$(Join-Path $WpfDir 'WindowsBase.dll')",
    "/r:$(Join-Path $WpfDir 'PresentationCore.dll')",
    "/r:$(Join-Path $WpfDir 'PresentationFramework.dll')",
    $SetupSrc
)
& $CscPath @CscArgs
if ($LASTEXITCODE -ne 0) { throw "Setup compiler failed." }

Remove-Item -Recurse -Force $WorkerStage -ErrorAction SilentlyContinue
Remove-Item -Recurse -Force $PatchStage -ErrorAction SilentlyContinue

# Sync version & artifact sizes into docs/release-manifest.json, docs/index.html, and README.md
$DocsDir = Join-Path $Root "docs"
$ManifestPath = Join-Path $DocsDir "release-manifest.json"
$WebsiteHtml = Join-Path $DocsDir "index.html"
$ReadmePath = Join-Path $Root "README.md"

$setupBytes = (Get-Item $SetupExe).Length
$patchBytes = (Get-Item $PatchZipPath).Length
$zipBytes = (Get-Item $FullZipPath).Length
$nowIso = (Get-Date).ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ")

if (Test-Path $DocsDir) {
    $manifestObj = [ordered]@{
        version = $AppVersion
        tag = $ReleaseTag
        title = "CrossBeam $ReleaseTag"
        publishedAt = $nowIso
        setupBytes = $setupBytes
        patchBytes = $patchBytes
        zipBytes = $zipBytes
        zipSha256 = $fullHash
        patchSha256 = $patchHash
    }
    $manifestJson = $manifestObj | ConvertTo-Json -Depth 4
    [System.IO.File]::WriteAllText($ManifestPath, $manifestJson + "`n", (New-Object System.Text.UTF8Encoding($false)))

    if (Test-Path $WebsiteHtml) {
        $html = [System.IO.File]::ReadAllText($WebsiteHtml, [System.Text.Encoding]::UTF8)
        $html = [regex]::Replace($html, "(tag_name:\s*')v[^']+(')", "`${1}$ReleaseTag`${2}")
        $html = [regex]::Replace($html, "(name:\s*'CrossBeam\s+)v[^\s—']+", "`${1}$ReleaseTag")
        $html = [regex]::Replace($html, "(published_at:\s*')[^']+(')", "`${1}$nowIso`${2}")
        $html = [regex]::Replace($html, "(\{\s*name:\s*'CrossBeamSetup\.exe',\s*size:\s*)\d+", "`${1}$setupBytes")
        $html = [regex]::Replace($html, "(\{\s*name:\s*'CrossBeam-app\.zip',\s*size:\s*)\d+", "`${1}$patchBytes")
        $html = [regex]::Replace($html, "(\{\s*name:\s*'CrossBeam-win-x64\.zip',\s*size:\s*)\d+", "`${1}$zipBytes")
        [System.IO.File]::WriteAllText($WebsiteHtml, $html, (New-Object System.Text.UTF8Encoding($false)))
    }
}

if (Test-Path $ReadmePath) {
    $readme = [System.IO.File]::ReadAllText($ReadmePath, [System.Text.Encoding]::UTF8)
    $readme = [regex]::Replace($readme, "Version-[0-9]+\.[0-9]+\.[0-9]+-38BDF8", "Version-$AppVersion-38BDF8")
    [System.IO.File]::WriteAllText($ReadmePath, $readme, (New-Object System.Text.UTF8Encoding($false)))
}

Write-Host ""
Write-Host "Release artifacts ready in ${PublishRoot}:" -ForegroundColor Green
Get-Item $SetupExe, $PatchZipPath, $PatchShaPath, $FullZipPath, $FullShaPath |
    Select-Object Name, @{N='SizeMB';E={[math]::Round($_.Length / 1MB, 2)}}, @{N='SizeKB';E={[math]::Round($_.Length / 1KB, 1)}} |
    Format-Table -AutoSize
