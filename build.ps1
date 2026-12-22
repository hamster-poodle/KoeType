# Build the local Windows x64 application.
[CmdletBinding()]
param([switch]$AssetsOnly, [switch]$Package, [switch]$Versioned, [string]$BundleDirectory)
$ErrorActionPreference = 'Stop'
if ($BundleDirectory) { $Package = $true }
if ($Package -and $AssetsOnly) { throw 'Choose either -Package or -AssetsOnly.' }
$app = Join-Path $PSScriptRoot 'app'
if ($BundleDirectory) {
    # The calling bundle build owns this fresh directory, including cleanup.
    $BundleDirectory = [IO.Path]::GetFullPath($BundleDirectory)
    New-Item -Type Directory -Path $BundleDirectory | Out-Null
    $app = Join-Path $BundleDirectory 'app'
} elseif ($Package) {
    # Never package files left by earlier builds, local tests or the running app.
    $stage = Join-Path ([IO.Path]::GetTempPath()) ('KoeType-' + [guid]::NewGuid().ToString('N'))
    $app = Join-Path $stage 'KoeType'
}
try {
$models = Join-Path $app 'models'
$native = Join-Path $app 'native'
[void](New-Item -ItemType Directory -Force -Path $models)

function Use-CachedAsset([string]$Path) {
    if (!$Package -or (Test-Path -LiteralPath $Path)) { return }
    $cached = Join-Path "$PSScriptRoot\app" ([IO.Path]::GetRelativePath($app, $Path))
    if (!(Test-Path -LiteralPath $cached -PathType Leaf)) { return }
    if ([IO.Path]::GetPathRoot($cached) -eq [IO.Path]::GetPathRoot($Path)) {
        New-Item -ItemType HardLink -Path $Path -Target $cached | Out-Null
    } else { Copy-Item -LiteralPath $cached -Destination $Path }
}

function Get-VerifiedFile([string]$Url, [string]$Path, [string]$Sha256) {
    if (Test-Path -LiteralPath $Path -PathType Leaf) {
        if ((Get-FileHash -LiteralPath $Path).Hash -ne $Sha256) {
            throw "Checksum mismatch: $Path"
        }
        return
    }
    $part = "$Path.$([guid]::NewGuid().ToString('N')).part"
    try {
        & curl.exe --fail --silent --show-error --location --retry 2 --connect-timeout 20 --max-time 900 --output $part $Url
        if ($LASTEXITCODE -or (Get-FileHash -LiteralPath $part).Hash -ne $Sha256) {
            throw "Download or checksum verification failed: $Url"
        }
        [IO.File]::Move($part, $Path)
    } finally {
        if (Test-Path -LiteralPath $part) { Remove-Item -LiteralPath $part }
    }
}

function Install-VerifiedNative {
    $cache = Join-Path ([IO.Path]::GetTempPath()) 'KoeType-build'
    [void](New-Item -ItemType Directory -Force -Path $cache)
    $archive = Join-Path $cache 'koetype-transcribe-0.6.0.tar.gz'
    Get-VerifiedFile 'https://github.com/handy-computer/transcribe.cpp/releases/download/v0.6.0/transcribe-native-0.6.0-windows-x86_64-cpu-vulkan.tar.gz' $archive 'd30604227513b5b6545544940806379b5d4e2349efd47265d4db6611cdab453f'
    $stage = Join-Path $app ('.native-' + [guid]::NewGuid().ToString('N'))
    [void](New-Item -ItemType Directory -Path $stage)
    try {
        & tar.exe -xf $archive -C $stage --strip-components 1
        if ($LASTEXITCODE -or !(Test-Path -LiteralPath (Join-Path $stage 'transcribe.dll'))) {
            throw 'Could not extract transcribe.cpp.'
        }
        if (!(Test-Path -LiteralPath $native)) {
            [IO.Directory]::Move($stage, $native)
        } else {
            # Repair missing files only; leave a different installed release untouched.
            $files = @(Get-ChildItem -LiteralPath $stage -File -Recurse)
            foreach ($dll in Get-ChildItem -LiteralPath $native -Filter '*.dll' -File -Force) {
                if (!(Test-Path -LiteralPath (Join-Path $stage $dll.Name) -PathType Leaf)) {
                    throw "Unexpected native library: $($dll.Name)"
                }
            }
            foreach ($item in $files) {
                $target = Join-Path $native $item.FullName.Substring($stage.Length + 1)
                if ((Test-Path -LiteralPath $target) -and (Get-FileHash -LiteralPath $target).Hash -ne (Get-FileHash -LiteralPath $item.FullName).Hash) {
                    throw "Existing file does not match transcribe.cpp 0.6.0: $target"
                }
            }
            foreach ($item in $files) {
                $target = Join-Path $native $item.FullName.Substring($stage.Length + 1)
                if (!(Test-Path -LiteralPath $target)) {
                    [void](New-Item -ItemType Directory -Path (Split-Path -Parent $target) -Force)
                    [IO.File]::Move($item.FullName, $target)
                }
            }
        }
    } finally {
        if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Recurse }
    }
}
Install-VerifiedNative
$contract = Get-Content -Raw -LiteralPath (Join-Path $native 'contract.json') | ConvertFrom-Json
if ($contract.version -ne '0.6.0' -or $contract.header_hash -ne 'bbf5386cbd965136') {
    throw "Incompatible transcribe.cpp library in $native"
}
# Cohere Transcribe 2 Nano handles both automatic and explicit language selection.
$licenses = Join-Path $app 'licenses'
[void](New-Item -ItemType Directory -Force -Path $licenses)
foreach ($asset in Import-Csv -LiteralPath (Join-Path $PSScriptRoot 'models.csv')) {
    if ($BundleDirectory -and $asset.path -eq 'licenses/mmBERT-MIT.txt') { continue }
    $target = Join-Path $app $asset.path
    Use-CachedAsset $target
    Get-VerifiedFile $asset.url $target $asset.sha256
}
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'THIRD_PARTY.md') -Destination $licenses
# In a bundle, HamType has already verified and staged these files and their license.
if (!$BundleDirectory) {
    $spelling = Get-Content -Raw -LiteralPath "$PSScriptRoot\spelling\assets.json" | ConvertFrom-Json -AsHashtable
    foreach ($name in $spelling.Keys) {
        $file = Join-Path $models $name
        Use-CachedAsset $file
        if (!(Test-Path $file)) {
            & python (Join-Path $PSScriptRoot 'spelling/prepare.py') $app
            if ($LASTEXITCODE) { throw 'mmBERT preparation failed.' }
        }
        if ((Get-FileHash $file).Hash -ne $spelling[$name]) { throw "Invalid spelling asset: $name" }
    }
}
$kana = @{
    'models/kana.bin' = 'ca71d7f1b35fda3da106f002a340891db4a201b5c71e41a5bd62bfd0c29bedad'
    'licenses/Mozc-LICENSE.txt' = '44cdd923b91ea9199293abecc2762c70c87dbf1e581c027a94c416368d1a648c'
}
foreach ($name in $kana.Keys) {
    $file = Join-Path $app $name
    Use-CachedAsset $file
    if (!(Test-Path $file)) {
        & python (Join-Path $PSScriptRoot 'spelling/prepare_kana.py') $app
        if ($LASTEXITCODE) { throw 'Kana dictionary preparation failed.' }
    }
    if ((Get-FileHash $file).Hash -ne $kana[$name]) { throw "Invalid kana asset: $name" }
}
Use-CachedAsset (Join-Path $licenses 'NAudio-MIT.txt')
Get-VerifiedFile 'https://raw.githubusercontent.com/naudio/NAudio/c89fee940ee6f8d7374d18714a6b85d8b7a18ab0/license.txt' (Join-Path $licenses 'NAudio-MIT.txt') '303e01786b271eb464b3f43d18a375f2f17d37bc708a37c2fdf45b289fb5bfaa'

if (!$AssetsOnly) {
    $options = @()
    if ($Package) {
        $options = @('--self-contained', 'true')
        if ($BundleDirectory) { $options += "-p:PortableLauncherPath=$BundleDirectory\KoeType.exe" }
    }
    & dotnet publish (Join-Path $PSScriptRoot 'src\KoeType.csproj') -c Release -o $app --nologo @options
    if ($LASTEXITCODE) { throw 'KoeType publish failed.' }
    $assets = Get-Content -Raw (Join-Path $PSScriptRoot 'src\obj\project.assets.json') | ConvertFrom-Json
    $ort = $assets.packageFolders.PSObject.Properties.Name | ForEach-Object { Join-Path $_ 'microsoft.ml.onnxruntime/1.31.0' } |
        Where-Object { Test-Path (Join-Path $_ 'LICENSE') } | Select-Object -First 1
    foreach ($notice in 'LICENSE','ThirdPartyNotices.txt') {
        Copy-Item (Join-Path $ort $notice) (Join-Path $licenses "onnxruntime-$notice")
    }
    if (!$Package) { Write-Output (Join-Path $app 'KoeType.exe'); return }

    if ($Versioned -or $BundleDirectory) {
        $updatesPath = "$PSScriptRoot\windows-updates.json"
        if ($BundleDirectory) {
            # HamType will check and install this same snapshot.
            [IO.File]::Copy($updatesPath, "$app\windows-updates.json")
            $updatesPath = "$app\windows-updates.json"
        }
        $updates = Get-Content -LiteralPath $updatesPath -Raw | ConvertFrom-Json -AsHashtable -NoEnumerate
        if ($updates['Bundle'] -isnot [string] -or $updates['Bundle'] -cnotin 'KoeType','HamType') {
            throw 'Invalid Bundle in windows-updates.json: expected KoeType or HamType.'
        }
        $version = [Diagnostics.FileVersionInfo]::GetVersionInfo("$app\KoeType.dll").ProductVersion.Split('+')[0]
        if (!$version -or ![object]::Equals($version, $updates['KoeType'])) {
            throw "KoeType.dll ($version) does not match windows-updates.json ($($updates['KoeType']))."
        }
    }

    $libraries = (Get-Content -LiteralPath "$app\KoeType.deps.json" -Raw | ConvertFrom-Json -AsHashtable).libraries.Keys
    foreach ($pack in 'netcore','windowsdesktop','tensors') {
        $id = if ($pack -eq 'tensors') { 'System.Numerics.Tensors' } else { "runtimepack.Microsoft.$pack.App.Runtime.win-x64" }
        $key = @($libraries -like "$id/*")
        if ($key.Count -ne 1) { throw "Expected one published $id package" }
        $folder = ($key[0] -replace '^runtimepack\.','').ToLowerInvariant()
        $path = $assets.packageFolders.PSObject.Properties.Name | ForEach-Object { Join-Path $_ $folder } |
            Where-Object { Test-Path -LiteralPath $_ -PathType Container } | Select-Object -First 1
        if (!$path) { throw "Missing runtime notices: $pack" }
        $license = if ($pack -eq 'windowsdesktop') { 'LICENSE' } else { 'LICENSE.TXT' }
        Copy-Item -LiteralPath (Join-Path $path $license) -Destination (Join-Path $licenses "$pack-LICENSE.txt")
        $notice = Join-Path $path 'THIRD-PARTY-NOTICES.TXT'
        if ($pack -ne 'windowsdesktop' -or (Test-Path -LiteralPath $notice)) {
            Copy-Item -LiteralPath $notice -Destination (Join-Path $licenses "$pack-THIRD-PARTY-NOTICES.txt")
        }
    }
    foreach ($guide in 'README.md','GUIDE.md') {
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot $guide) -Destination $app
    }
    $illustrations = Join-Path $app 'docs\readme'
    [void](New-Item -ItemType Directory -Force -Path $illustrations)
    foreach ($image in 'koetype.svg','windows.svg','mac.svg','dictation.svg') {
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot "docs\readme\$image") -Destination $illustrations
    }
    Move-Item -LiteralPath (Join-Path $licenses 'THIRD_PARTY.md') -Destination $app
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'LICENSE') -Destination $app
    if ($BundleDirectory) { return }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zipName = 'KoeType-Windows-x64.zip'
    if ($Versioned) {
        $zipName = "KoeType-$version-Windows-x64.zip"
    }
    $zip = Join-Path $PSScriptRoot $zipName
    $part = "$zip.$([guid]::NewGuid().ToString('N')).part"
    try {
        [IO.Compression.ZipFile]::CreateFromDirectory($app, $part, [IO.Compression.CompressionLevel]::Fastest, $true)
        $hash = (Get-FileHash -LiteralPath $part -Algorithm SHA256).Hash.ToLowerInvariant()
        Move-Item -LiteralPath $part -Destination $zip -Force
        [IO.File]::WriteAllText("$zip.sha256", "$hash  $zipName`n", [Text.Encoding]::ASCII)
        Write-Output $zip
    } finally {
        if (Test-Path -LiteralPath $part) { Remove-Item -LiteralPath $part }
    }
}
} finally {
    if ($Package -and !$BundleDirectory -and (Test-Path -LiteralPath $stage)) { Remove-Item -LiteralPath $stage -Force -Recurse }
}
