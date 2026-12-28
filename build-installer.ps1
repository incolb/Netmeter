$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
try { [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12 } catch { }

function Find-Iscc {
    $candidates = @(
        "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
        "${env:ProgramFiles}\Inno Setup 6\ISCC.exe",
        "${env:LOCALAPPDATA}\Programs\Inno Setup 6\ISCC.exe"
    )
    return $candidates | Where-Object { Test-Path $_ } | Select-Object -First 1
}

$iscc = Find-Iscc
if (-not $iscc) { throw "Inno Setup 6 (ISCC.exe) topilmadi." }

[xml]$proj = Get-Content (Join-Path $PSScriptRoot 'NetMeter.csproj')
$version = ($proj.Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { $_ } | Select-Object -First 1)
if (-not $version) { $version = '2.0.0' }

$publishDir = Join-Path $PSScriptRoot 'publish'
Get-Process -Name NetMeter -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$publishDir*" } | Stop-Process -Force -ErrorAction SilentlyContinue
if (Test-Path $publishDir) { Remove-Item $publishDir -Recurse -Force }

Write-Host "==> dotnet publish NetMeter.Service (win-x64, self-contained)..." -ForegroundColor Cyan
dotnet publish (Join-Path $PSScriptRoot 'NetMeter.Service\NetMeter.Service.csproj') -c Release -r win-x64 --self-contained true `
    -p:DebugType=none -o $publishDir
if ($LASTEXITCODE -ne 0) { throw "NetMeter.Service publish xato bilan tugadi (kod $LASTEXITCODE)." }

Write-Host "==> dotnet publish NetMeter UI (win-x64, self-contained)..." -ForegroundColor Cyan
dotnet publish (Join-Path $PSScriptRoot 'NetMeter.csproj') -c Release -r win-x64 --self-contained true `
    -p:DebugType=none -o $publishDir
if ($LASTEXITCODE -ne 0) { throw "NetMeter UI publish xato bilan tugadi (kod $LASTEXITCODE)." }

# WinDivert.dll va WinDivert64.sys ni publish\ ildiziga nusxalash
$wdCandidates = @(
    (Join-Path $publishDir 'runtimes\win-x64\native'),
    (Join-Path $PSScriptRoot 'NetMeter.Core\bin\Release\net8.0-windows\runtimes\win-x64\native'),
    (Join-Path $PSScriptRoot 'NetMeter.Core\bin\Release\net8.0-windows')
)
foreach ($f in @('WinDivert.dll', 'WinDivert64.sys')) {
    $dst = Join-Path $publishDir $f
    if (-not (Test-Path $dst)) {
        foreach ($dir in $wdCandidates) {
            $src = Join-Path $dir $f
            if (Test-Path $src) {
                Copy-Item $src $dst -Force
                break
            }
        }
    }
    if (-not (Test-Path $dst)) {
        throw "Kritik drayver fayli topilmadi: $f (publish papkasida bo'lishi shart!)"
    }
}

Write-Host "==> Inno Setup kompilyatsiyasi..." -ForegroundColor Cyan
& $iscc "/DMyAppVersion=$version" (Join-Path $PSScriptRoot 'installer\NetMeter.iss')
if ($LASTEXITCODE -ne 0) { throw "ISCC xato bilan tugadi (kod $LASTEXITCODE)." }

Write-Host "`nTayyor: $(Join-Path $PSScriptRoot 'dist\NetMeter-Installer.exe')" -ForegroundColor Green
