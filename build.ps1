<#
.SYNOPSIS
    Builds Aeris 3.0 (App + Audio + CLI + Service + Recovery + Tests + Liquid Glass WPF Setup)
    and outputs the unified single-file installer dist\Aeris-Setup.exe.
.EXAMPLE
    .\build.ps1
#>
[CmdletBinding()]
param(
    [switch]$SkipTests,
    [switch]$SkipInstaller,
    [switch]$IncludePreviewFrames
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
Set-Location $root

$usbipUrl = 'https://github.com/vadimgrn/usbip-win2/releases/download/v0.9.8.1/USBip-0.9.8.1-x64.exe'
$usbipHash = '38CAD6D4432B52D5BB9409D9AD03B72FDFFC4ADA4CD3A48FBECA1A2752A8518A'
$depsDir = Join-Path $root '.build\deps'
$usbipPath = Join-Path $depsDir 'USBip-0.9.8.1-x64.exe'

Write-Host '=== 1. Verifying signed usbip-win2 0.9.8.1 ===' -ForegroundColor Cyan
New-Item -ItemType Directory -Force -Path $depsDir | Out-Null
if (-not (Test-Path $usbipPath)) {
    Write-Host "Downloading $usbipUrl ..."
    Invoke-WebRequest -Uri $usbipUrl -OutFile $usbipPath -UseBasicParsing
}
$actualHash = (Get-FileHash -Path $usbipPath -Algorithm SHA256).Hash.ToUpperInvariant()
if ($actualHash -ne $usbipHash) {
    throw "SHA-256 mismatch for $usbipPath. Expected $usbipHash, got $actualHash."
}
$sig = Get-AuthenticodeSignature -FilePath $usbipPath
if ($sig.Status -ne 'Valid') {
    throw "Authenticode verification failed for $usbipPath (Status: $($sig.Status))."
}
Write-Host "Verified usbip-win2 0.9.8.1 (SHA-256 OK, Signed by $($sig.SignerCertificate.Subject))"

Write-Host '=== 1.5. Compiling HLSL SM5.0 Liquid Glass shaders ===' -ForegroundColor Cyan
$fxc = Get-ChildItem -Path "${env:ProgramFiles(x86)}\Windows Kits\10\bin" -Recurse -Filter 'fxc.exe' -ErrorAction SilentlyContinue |
    Where-Object { $_.FullName -like '*\x64\fxc.exe' } |
    Sort-Object FullName -Descending |
    Select-Object -First 1 -ExpandProperty FullName
$shaderDir = Join-Path $root 'src\Aeris.App\Shaders'
$csoDir = Join-Path $shaderDir 'Compiled'
New-Item -ItemType Directory -Force -Path $csoDir | Out-Null
if ($fxc) {
    $shaderJobs = @(
        @{ File = 'SceneBackground.hlsl'; Entry = 'VSMain'; Profile = 'vs_5_0'; Out = 'SceneBackground.vs.cso' },
        @{ File = 'SceneBackground.hlsl'; Entry = 'PSMain'; Profile = 'ps_5_0'; Out = 'SceneBackground.ps.cso' },
        @{ File = 'BlurPass.hlsl';        Entry = 'VSMain'; Profile = 'vs_5_0'; Out = 'BlurPass.vs.cso' },
        @{ File = 'BlurPass.hlsl';        Entry = 'PSMain'; Profile = 'ps_5_0'; Out = 'BlurPass.ps.cso' },
        @{ File = 'LiquidGlass.hlsl';     Entry = 'VSMain'; Profile = 'vs_5_0'; Out = 'LiquidGlass.vs.cso' },
        @{ File = 'LiquidGlass.hlsl';     Entry = 'PSMain'; Profile = 'ps_5_0'; Out = 'LiquidGlass.ps.cso' }
    )
    foreach ($job in $shaderJobs) {
        $srcFile = Join-Path $shaderDir $job.File
        $outFile = Join-Path $csoDir $job.Out
        & $fxc /nologo /O3 /T $job.Profile /E $job.Entry /I $shaderDir /Fo $outFile $srcFile | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "HLSL shader compilation failed: $($job.File) ($($job.Entry))" }
    }
    Write-Host "Compiled 6 HLSL SM5.0 shaders via $fxc"
} else {
    Write-Host 'fxc.exe not found; using precompiled Shaders\Compiled\*.cso bytecode.' -ForegroundColor Yellow
}

if (-not $SkipTests) {
    Write-Host '=== 2. Running unit tests ===' -ForegroundColor Cyan
    dotnet test tests\Aeris.Core.Tests\Aeris.Core.Tests.csproj -c Release --nologo
    if ($LASTEXITCODE -ne 0) { throw 'Unit tests failed.' }
}

Write-Host '=== 3. Publishing Aeris.App, Aeris.Cli, Aeris.Service, and Aeris.Recovery ===' -ForegroundColor Cyan
$stageDir = Join-Path $root '.build\stage'
Remove-Item -Recurse -Force -ErrorAction SilentlyContinue $stageDir
New-Item -ItemType Directory -Force -Path $stageDir | Out-Null

$appStage = Join-Path $stageDir 'app'
$cliStage = Join-Path $stageDir 'cli'
$svcStage = Join-Path $stageDir 'service'

dotnet publish src\Aeris.App\Aeris.App.csproj -c Release -r win-x64 --self-contained true -p:SatelliteResourceLanguages=en%3Bru -p:DebugType=None -p:DebugSymbols=false -o $appStage --nologo
if ($LASTEXITCODE -ne 0) { throw 'Failed to publish Aeris.App.' }

dotnet publish src\Aeris.Cli\Aeris.Cli.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:DebugType=None -p:DebugSymbols=false -o $cliStage --nologo
if ($LASTEXITCODE -ne 0) { throw 'Failed to publish Aeris.Cli.' }

dotnet publish src\Aeris.Service\Aeris.Service.csproj -c Release -r win-x64 --self-contained true -p:SatelliteResourceLanguages=en%3Bru -p:DebugType=None -p:DebugSymbols=false -o $svcStage --nologo
if ($LASTEXITCODE -ne 0) { throw 'Failed to publish Aeris.Service.' }

dotnet publish src\Aeris.Recovery\Aeris.Recovery.csproj -c Release -r win-x64 --self-contained true -p:SatelliteResourceLanguages=en%3Bru -p:DebugType=None -p:DebugSymbols=false -o $svcStage --nologo
if ($LASTEXITCODE -ne 0) { throw 'Failed to publish Aeris.Recovery.' }

if (-not $SkipInstaller) {
    Write-Host '=== 4. Packing compressed setup payload ===' -ForegroundColor Cyan
    $payloadRoot = Join-Path $stageDir 'payload_root'
    $payloadZip = Join-Path $stageDir 'payload.zip'
    New-Item -ItemType Directory -Force -Path $payloadRoot | Out-Null

    Copy-Item -Recurse -Force (Join-Path $appStage '*') $payloadRoot
    Copy-Item -Force (Join-Path $cliStage 'aeris-cli.exe') $payloadRoot

    # Optional local preview case-animation frames (excluded from public builds unless -IncludePreviewFrames is specified)
    $previewZip = Join-Path $stageDir 'case_open_preview.zip'
    if ($IncludePreviewFrames) {
        $localFramesSrc = Join-Path $root 'local-assets\CaseAnimation\Frames'
        if (Test-Path (Join-Path $localFramesSrc 'Open\000.png')) {
            $dstFrames = Join-Path $payloadRoot 'Assets\CaseAnimation\Frames'
            New-Item -ItemType Directory -Force -Path $dstFrames | Out-Null
            Copy-Item -Recurse -Force (Join-Path $localFramesSrc '*') $dstFrames
            Write-Host "Included local preview case-animation frames into payload ($dstFrames)" -ForegroundColor Yellow

            # Pack short Open/000..077 preview zip for Setup Step 0
            $shortStage = Join-Path $stageDir 'setup_open_short'
            New-Item -ItemType Directory -Force -Path $shortStage | Out-Null
            for ($i = 0; $i -le 77; $i++) {
                $f = Join-Path $localFramesSrc ("Open\{0:D3}.png" -f $i)
                if (Test-Path $f) { Copy-Item -Force $f (Join-Path $shortStage ("{0:D3}.png" -f $i)) }
            }
            Add-Type -AssemblyName System.IO.Compression.FileSystem
            if (Test-Path $previewZip) { Remove-Item -Force $previewZip }
            [System.IO.Compression.ZipFile]::CreateFromDirectory($shortStage, $previewZip, [System.IO.Compression.CompressionLevel]::Optimal, $false)
        } else {
            Write-Host "Warning: -IncludePreviewFrames set, but $localFramesSrc\Open\000.png was not found." -ForegroundColor Yellow
        }
    }
    $payloadSvc = Join-Path $payloadRoot 'service'
    New-Item -ItemType Directory -Force -Path $payloadSvc | Out-Null
    Copy-Item -Recurse -Force (Join-Path $svcStage '*') $payloadSvc

    Copy-Item -Force (Join-Path $root 'LICENSE') $payloadRoot
    Copy-Item -Force (Join-Path $root 'THIRD_PARTY_NOTICES.md') $payloadRoot

    $payloadDeps = Join-Path $payloadRoot 'deps'
    New-Item -ItemType Directory -Force -Path $payloadDeps | Out-Null
    Copy-Item -Force $usbipPath (Join-Path $payloadDeps 'USBip-0.9.8.1-x64.exe')

    # Strip .pdb debug symbols from installer payload to keep download slim
    Get-ChildItem -Path $payloadRoot -Recurse -Filter '*.pdb' | Remove-Item -Force -ErrorAction SilentlyContinue

    Add-Type -AssemblyName System.IO.Compression.FileSystem
    if (Test-Path $payloadZip) { Remove-Item -Force $payloadZip }
    [System.IO.Compression.ZipFile]::CreateFromDirectory($payloadRoot, $payloadZip, [System.IO.Compression.CompressionLevel]::Optimal, $false)
    $zipMb = [Math]::Round((Get-Item $payloadZip).Length / 1MB, 1)
    Write-Host "Packed payload.zip ($zipMb MB)"

    Write-Host '=== 5. Building Liquid Glass single-file dist\Aeris-Setup.exe ===' -ForegroundColor Cyan
    $setupOut = Join-Path $stageDir 'setup_out'
    $includeAnimProp = if ($IncludePreviewFrames) { 'true' } else { 'false' }
    dotnet publish src\Aeris.Setup\Aeris.Setup.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:IncludeLocalCaseAnimation=$includeAnimProp -p:DebugType=None -p:DebugSymbols=false -o $setupOut --nologo
    if ($LASTEXITCODE -ne 0) { throw 'Failed to build Aeris.Setup.' }

    $distDir = Join-Path $root 'dist'
    New-Item -ItemType Directory -Force -Path $distDir | Out-Null
    $setupExe = Join-Path $distDir 'Aeris-Setup.exe'
    Copy-Item -Force (Join-Path $setupOut 'Aeris-Setup.exe') $setupExe

    $sizeMb = [Math]::Round((Get-Item $setupExe).Length / 1MB, 1)
    $setupHash = (Get-FileHash -Path $setupExe -Algorithm SHA256).Hash.ToUpperInvariant()
    Write-Host "Built Liquid Glass installer: $setupExe ($sizeMb MB)" -ForegroundColor Green
    Write-Host "SHA-256 (Aeris-Setup.exe): $setupHash" -ForegroundColor Cyan
}
