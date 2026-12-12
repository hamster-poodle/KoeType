#requires -Version 7.6
# Japanese and English dictation through the product path, alternating recordings under both UI
# languages: each recording is identified from its own speech and the language is not carried over.
# Pass the samples directory from transcribe.cpp v0.6.0 (jfk.wav and fleurs-ja.wav, the latter from
# Google FLEURS, CC BY 4.0). No microphone is used. Wider coverage: multilingual-dictation.ps1.
param(
    [Parameter(Mandatory)][string]$SamplesDirectory,
    [string]$AssemblyPath = (Join-Path $PSScriptRoot '..\app\KoeType.dll'),
    [string]$AppDirectory = (Join-Path $PSScriptRoot '..\app')
)
$ErrorActionPreference = 'Stop'
$app = (Resolve-Path $AppDirectory).Path
$SamplesDirectory = (Resolve-Path -LiteralPath $SamplesDirectory).Path
Add-Type -AssemblyName System.Windows.Forms
[void][Reflection.Assembly]::LoadFrom((Join-Path $app 'NAudio.Core.dll'))
$product = [Reflection.Assembly]::LoadFrom((Resolve-Path $AssemblyPath).Path)
$engine = [Activator]::CreateInstance($product.GetType('KoeType.MultilingualRecognizer', $true),
    [string[]]@((Join-Path $app 'native'), (Join-Path $app 'models')))

function Test-Recording([string[]]$Clips, [string[]]$Expected) {
    $recording = [Activator]::CreateInstance($product.GetType('KoeType.RecordingLanguage', $true), $true)
    $recognizer = $engine
    $decode = [Func[single[], Threading.CancellationToken, string]] {
        param($samples, $token)
        $recognizer.Transcribe($samples, $recording, $token)
    }.GetNewClosure()
    $buffer = [Activator]::CreateInstance($product.GetType('KoeType.AudioBuffer', $true), $true)
    try {
        $packet = [byte[]]::new(1280)
        foreach ($clip in $Clips) {
            $reader = [NAudio.Wave.WaveFileReader]::new((Join-Path $SamplesDirectory $clip))
            try {
                $format = $reader.WaveFormat
                if ($format.SampleRate -ne 16000 -or $format.Channels -ne 1 -or $format.BitsPerSample -ne 16) {
                    throw "Expected 16 kHz mono PCM16: $clip"
                }
                while (($count = $reader.Read($packet, 0, $packet.Length)) -gt 0) { $buffer.Append($packet, $count) }
            } finally { $reader.Dispose() }
        }
        $buffer.Complete($null)
        $text = $buffer.Transcribe($decode, [Threading.CancellationToken]::None)
        $offset = 0
        foreach ($word in $Expected) {
            $index = $text.IndexOf($word, $offset, [StringComparison]::OrdinalIgnoreCase)
            if ($index -lt 0) { throw "Missing or reordered '$word' in reference transcript: $text" }
            $offset = $index + $word.Length
        }
        "PASS  $($Clips -join ' + ')"
    } finally { $buffer.Dispose() }
}

try {
    $ui = $product.GetType('KoeType.Desktop.UiLanguage', $true).GetMethod('Apply')
    $ja = 'fleurs-ja.wav'
    $en = 'jfk.wav'
    [void]$ui.Invoke($null, @('ja'))
    Test-Recording @($en) @('fellow Americans', 'country')
    Test-Recording @($ja) @('インターネット', '検索')
    Test-Recording @($en, $en) @('fellow Americans', 'country', 'fellow Americans', 'country')
    [void]$ui.Invoke($null, @('en'))
    Test-Recording @($ja) @('インターネット', '検索')
    Test-Recording @($en) @('fellow Americans', 'country')
    Test-Recording @($ja, $ja) @('インターネット', 'インターネット')
} finally { $engine.Dispose() }
