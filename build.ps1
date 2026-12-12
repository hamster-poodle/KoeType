# Build the local Windows x64 application. Nothing is downloaded at app startup.
[CmdletBinding()]
param([switch]$AssetsOnly)
$ErrorActionPreference = 'Stop'
$app = Join-Path $PSScriptRoot 'app'
$models = Join-Path $app 'models'
$native = Join-Path $app 'native'
[void](New-Item -ItemType Directory -Force -Path $models)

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
# Speech recognition: the recording's language is identified from audio (VoxLingua107, limited to the
# recognizer's languages), then transcribed by Cohere Transcribe 2.0 Nano (14 languages).
$licenses = Join-Path $app 'licenses'
[void](New-Item -ItemType Directory -Force -Path $licenses)
foreach ($asset in Import-Csv -LiteralPath (Join-Path $PSScriptRoot 'models.csv')) {
    Get-VerifiedFile $asset.url (Join-Path $app $asset.path) $asset.sha256
}
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'THIRD_PARTY.md') -Destination $licenses
Get-VerifiedFile 'https://raw.githubusercontent.com/naudio/NAudio/c89fee940ee6f8d7374d18714a6b85d8b7a18ab0/license.txt' (Join-Path $licenses 'NAudio-MIT.txt') '303e01786b271eb464b3f43d18a375f2f17d37bc708a37c2fdf45b289fb5bfaa'

if (!$AssetsOnly) {
    & dotnet publish (Join-Path $PSScriptRoot 'src\KoeType.csproj') -c Release -o $app --nologo
    if ($LASTEXITCODE) { throw 'KoeType publish failed.' }
    Write-Output (Join-Path $app 'KoeType.exe')
}
