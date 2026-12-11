param(
    [string]$DotnetPath = "C:\Users\Admin\AppData\Local\Microsoft\dotnet\dotnet.exe",
    [string]$CscPath = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe",
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"
$Root = $PSScriptRoot
$PublishRoot = Join-Path $Root "publish"
$WorkerStage = Join-Path $PublishRoot "_worker"
$AppStage = Join-Path $PublishRoot "app"
$ZipPath = Join-Path $PublishRoot "CrossBeam-win-x64.zip"
$ShaPath = Join-Path $PublishRoot "CrossBeam-win-x64.zip.sha256"
$SetupExe = Join-Path $PublishRoot "CrossBeamSetup.exe"

Write-Host "==> Cleaning previous publish output..." -ForegroundColor Cyan
if (Test-Path $WorkerStage) { Remove-Item -Recurse -Force $WorkerStage }
if (Test-Path $AppStage) { Remove-Item -Recurse -Force $AppStage }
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
# Ensure UI's deps/assemblies aren't overwritten if identical, or keep UI's top-level runtime files
& $DotnetPath publish (Join-Path $Root "src\CrossBeam.UI\CrossBeam.UI.csproj") `
    -c $Configuration -p:Platform=x64 -r win-x64 --self-contained true --no-restore -o $AppStage | Out-Null

# Remove debug PDBs from end-user release zip to shrink archive size
Get-ChildItem -Path $AppStage -Filter "*.pdb" -Recurse | Remove-Item -Force -ErrorAction SilentlyContinue

Write-Host "==> Creating release archive $ZipPath..." -ForegroundColor Cyan
if (Test-Path $ZipPath) { Remove-Item -Force $ZipPath }
Compress-Archive -Path (Join-Path $AppStage "*") -DestinationPath $ZipPath -CompressionLevel Optimal

$hash = (Get-FileHash -Path $ZipPath -Algorithm SHA256).Hash.ToLowerInvariant()
"$hash  CrossBeam-win-x64.zip" | Out-File -FilePath $ShaPath -Encoding ascii

Write-Host "==> Compiling tiny online GitHub installer CrossBeamSetup.exe..." -ForegroundColor Cyan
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

Write-Host ""
Write-Host "Release artifacts ready in ${PublishRoot}:" -ForegroundColor Green
Get-Item $SetupExe, $ZipPath, $ShaPath | Select-Object Name, @{N='SizeMB';E={[math]::Round($_.Length / 1MB, 2)}}, @{N='SizeKB';E={[math]::Round($_.Length / 1KB, 1)}} | Format-Table -AutoSize
