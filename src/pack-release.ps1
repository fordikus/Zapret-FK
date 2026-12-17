param(
    [string]$Version = 'v1.5.3',
    [string]$AppExeOverride = ''
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$releaseDir = Join-Path $root 'release'
$zipName = "Zapret-FK-$Version.zip"
$zipPath = Join-Path $releaseDir $zipName

$stageRoot = Join-Path $env:TEMP ("zfk_release_stage_" + [DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds())
$packageDir = Join-Path $stageRoot 'Zapret-FK'

try {
    New-Item -ItemType Directory -Path $releaseDir -Force | Out-Null
    New-Item -ItemType Directory -Path $packageDir -Force | Out-Null

    # Remove previous release archives so only the clean target release remains
    Get-ChildItem -Path $releaseDir -Filter 'Zapret-FK-*.zip' -File -ErrorAction SilentlyContinue | Remove-Item -Force

    foreach ($dirName in @('app', 'bin', 'lists', 'lua', 'scripts', 'strategies')) {
        $srcDir = Join-Path $root $dirName
        if (Test-Path $srcDir) {
            Copy-Item -Path $srcDir -Destination (Join-Path $packageDir $dirName) -Recurse -Force
        }
    }

    if (-not [string]::IsNullOrWhiteSpace($AppExeOverride) -and (Test-Path $AppExeOverride)) {
        $destApp = Join-Path $packageDir 'app'
        New-Item -ItemType Directory -Path $destApp -Force | Out-Null
        Copy-Item -Path $AppExeOverride -Destination (Join-Path $destApp 'ZapretFK.exe') -Force
    }

    # Include ZapretFK.bat, install.ps1, and ONLY clean data\flowseal-strategies.json (NEVER personal keys/configs!)
    foreach ($rootFile in @('ZapretFK.bat', 'install.ps1')) {
        $rf = Join-Path $root $rootFile
        if (Test-Path $rf) {
            Copy-Item -Path $rf -Destination (Join-Path $packageDir $rootFile) -Force
        }
    }

    $destData = Join-Path $packageDir 'data'
    New-Item -ItemType Directory -Path $destData -Force | Out-Null
    $stratsSrc = Join-Path $root 'data\flowseal-strategies.json'
    if (Test-Path $stratsSrc) {
        Copy-Item -Path $stratsSrc -Destination (Join-Path $destData 'flowseal-strategies.json') -Force
    }

    # Reset dynamic lists to clean out-of-the-box state in the archive (preserve ipset-all.txt.backup & ipset-aws-game.txt)
    $destLists = Join-Path $packageDir 'lists'
    Set-Content -Path (Join-Path $destLists 'ipset-all.txt') -Value "203.0.113.113/32" -Encoding UTF8
    Set-Content -Path (Join-Path $destLists 'ipset-exclude-user.txt') -Value "203.0.113.113/32" -Encoding UTF8
    Set-Content -Path (Join-Path $destLists 'list-general-user.txt') -Value "# Never leave this file empty`ndomain.example.abc" -Encoding UTF8
    Set-Content -Path (Join-Path $destLists 'list-exclude-user.txt') -Value "domain.example.abc" -Encoding UTF8

    # Scrub any accidental logs or personal state
    Get-ChildItem -Path $packageDir -Recurse -File | Where-Object {
        $_.Extension -eq '.log' -or
        $_.Name -in @('zfk-cli-config.json', 'usque-config.json', 'ZapretFK_AWG.conf', 'vpn-exclude.txt')
    } | Remove-Item -Force

    if (Test-Path $zipPath) { Remove-Item -Path $zipPath -Force }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [System.IO.Compression.ZipFile]::CreateFromDirectory($stageRoot, $zipPath, [System.IO.Compression.CompressionLevel]::Optimal, $false)
    Write-Host "Packaged clean release: $zipPath"
}
finally {
    if (Test-Path $stageRoot) {
        Remove-Item -Path $stageRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
}
