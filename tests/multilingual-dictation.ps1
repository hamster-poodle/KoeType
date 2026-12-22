#requires -Version 7.6
# Offline end-to-end check of per-recording language identification and native-script output
# through the dictation path (AudioBuffer windows -> MultilingualRecognizer -> Cohere Transcribe 2.0 Nano).
# No microphone is used. Auto mode is judged by the actual text: Cohere does not emit language codes.
#   -SamplesDirectory: transcribe.cpp v0.6.0 samples/ (FLEURS clips, CC BY 4.0; jfk.wav).
#   -KoreanGreeting:   native-speaker 안녕하세요 (default: tests/fixtures/ko-greeting.wav).
#   -ExtraClips:       optional WAVs (e.g. ambiguous accented Korean). Printed in auto mode, never asserted;
#                      with the explicit speech language ko they must come out in Hangul.
# Recordings share one recognizer, so a language hint leaking to the next recording would show up.
# Only the languages listed below are exercised; others are not claimed by this test.
param(
    [Parameter(Mandatory)][string]$SamplesDirectory,
    [string]$KoreanGreeting = (Join-Path $PSScriptRoot 'fixtures\ko-greeting.wav'),
    [string[]]$ExtraClips = @(),
    [string]$AssemblyPath = (Join-Path $PSScriptRoot '..\app\KoeType.dll'),
    [string]$AppDirectory = (Join-Path $PSScriptRoot '..\app')
)
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$app = (Resolve-Path $AppDirectory).Path
$SamplesDirectory = (Resolve-Path -LiteralPath $SamplesDirectory).Path
$greeting = (Resolve-Path -LiteralPath $KoreanGreeting).Path
Add-Type -AssemblyName System.Windows.Forms
[void][Reflection.Assembly]::LoadFrom((Join-Path $app 'NAudio.Core.dll'))
$product = [Reflection.Assembly]::LoadFrom((Resolve-Path $AssemblyPath).Path)
$serviceType = $product.GetType('KoeType.DictationService', $true)
$base = [AppContext]::GetData('APP_CONTEXT_BASE_DIRECTORY')
try {
    [AppContext]::SetData('APP_CONTEXT_BASE_DIRECTORY', $app)
    $service = [Activator]::CreateInstance($serviceType)
} finally { [AppContext]::SetData('APP_CONTEXT_BASE_DIRECTORY', $base) }
$flags = [Reflection.BindingFlags]'Instance,NonPublic'
$preload = $serviceType.GetField('recognizer', $flags).GetValue($service)
$decode = $serviceType.GetMethod('Recognize', $flags)
$ui = $product.GetType('KoeType.Desktop.UiLanguage', $true).GetMethod('Apply')

$scripts = @{
    Hangul   = '[\uAC00-\uD7A3]'
    Kana     = '[\u3041-\u30FF]'
    Han      = '[\u4E00-\u9FFF]'
    Cyrillic = '[\u0400-\u04FF]'
    Arabic   = '[\u0600-\u06FF]'
    Latin    = '[A-Za-z]'
}
$latin = 'Latin', @('Kana', 'Hangul', 'Han', 'Cyrillic', 'Arabic')
# Required script and scripts that must not appear, per spoken language.
$expect = @{
    en = $latin; de = $latin; fr = $latin; es = $latin; vi = $latin
    ja = 'Kana', @('Hangul', 'Cyrillic', 'Arabic')
    ko = 'Hangul', @('Kana', 'Han', 'Cyrillic', 'Arabic', 'Latin')
    zh = 'Han', @('Kana', 'Hangul', 'Cyrillic', 'Arabic')
    ar = 'Arabic', @('Kana', 'Hangul', 'Han', 'Cyrillic')
}

function Read-Pcm([string]$path) {
    $reader = [NAudio.Wave.WaveFileReader]::new($path)
    try {
        $f = $reader.WaveFormat
        if ($f.SampleRate -ne 16000 -or $f.Channels -ne 1 -or $f.BitsPerSample -ne 16) { throw "Expected 16 kHz mono PCM16: $path" }
        $bytes = [byte[]]::new($reader.Length)
        [void]$reader.Read($bytes, 0, $bytes.Length)
        , $bytes
    } finally { $reader.Dispose() }
}

$recordingType = $product.GetType('KoeType.RecordingLanguage', $true)
function New-Recording([string]$Requested) {
    if ($Requested) { [Activator]::CreateInstance($recordingType, [Reflection.BindingFlags]'Instance,Public,NonPublic', $null, [object[]]@($Requested), $null) }
    else { [Activator]::CreateInstance($recordingType, $true) }
}

$script:failures = 0
# One recording: clips are appended in 40 ms packets like the microphone, 0.5 s apart.
function Get-ClipPath([string]$clip) {
    if ([IO.Path]::IsPathRooted($clip)) { $clip } else { Join-Path $SamplesDirectory $clip }
}

# One recording through AudioBuffer windows; returns the text and the per-window runs.
function Invoke-Recording([string[]]$Clips, [string]$Requested) {
    # -Requested fixes the spoken language for this recording (the engine API); otherwise it is identified.
    $recording = New-Recording $Requested
    $windows = [Collections.Generic.List[object]]::new()
    $recognizer = $service
    $method = $decode
    $loaded = $preload
    $recognize = [Func[single[], Threading.CancellationToken, string]] {
        param($samples, $token)
        $text = $method.Invoke($recognizer, @($samples, $recording, $token))
        if ($loaded.Result.LastRun) { $windows.Add($loaded.Result.LastRun) }
        $text
    }.GetNewClosure()
    $buffer = [Activator]::CreateInstance($product.GetType('KoeType.AudioBuffer', $true), $true)
    $pause = [byte[]]::new(16000)
    try {
        $packet = [byte[]]::new(1280)
        foreach ($clip in $Clips) {
            $pcm = Read-Pcm (Get-ClipPath $clip)
            for ($i = 0; $i -lt $pcm.Length; $i += 1280) {
                $n = [Math]::Min(1280, $pcm.Length - $i)
                [Array]::Copy($pcm, $i, $packet, 0, $n)
                $buffer.Append($packet, $n)
            }
            $buffer.Append($pause, $pause.Length)
        }
        $buffer.Complete($null)
        $watch = [Diagnostics.Stopwatch]::StartNew()
        $text = $buffer.Transcribe($recognize, [Threading.CancellationToken]::None)
        [pscustomobject]@{ Text = $text; Windows = $windows; Elapsed = $watch.ElapsedMilliseconds }
    } finally { $buffer.Dispose() }
}

function Test-Recording([string[]]$Clips, [string]$Language, [string[]]$Contains = @(), [switch]$ReportOnly, [string]$Requested) {
    $result = Invoke-Recording $Clips $Requested
    $text = $result.Text
    $windows = $result.Windows
    $elapsed = $result.Elapsed

    $label = (($Clips | ForEach-Object { Split-Path -Leaf $_ }) -join ' + ') + $(if ($Requested) { " [speech language $Requested]" })
    $detail = ($windows | ForEach-Object { '{0} {1} {2:0.0}s {3}ms' -f ($_.Language ?? 'auto'), $_.Engine, $_.Seconds, $_.Milliseconds }) -join ' | '
    if ($ReportOnly) {
        "INFO  $label"
    } else {
        $problems = @()
        foreach ($w in $windows) {
            if ([string]$w.Language -cne $Requested) { $problems += "unexpected language hint: $($w.Language)" }
            if ($w.Engine -ne 'cohere') { $problems += "window engine $($w.Engine)" }
        }
        if (!$windows.Count) { $problems += 'nothing recognized' }
        $want, $forbid = $expect[$Language]
        if ($text -notmatch $scripts[$want]) { $problems += "lacks $want script" }
        foreach ($s in $forbid) { if ($text -match $scripts[$s]) { $problems += "contains $s script" } }
        $offset = 0
        foreach ($word in $Contains) {
            $index = $text.IndexOf($word, $offset, [StringComparison]::OrdinalIgnoreCase)
            if ($index -lt 0) { $problems += "missing or reordered '$word'"; break }
            $offset = $index + $word.Length
        }
        if ($problems) { $script:failures++; "FAIL  $label  ($($problems -join '; '))" } else { "PASS  $label" }
    }
    "      $detail  total ${elapsed}ms"
    "      $text"
}

try {
    if ($preload -isnot [Threading.Tasks.Task] -or $service.Engines.Count) { throw 'Expected preload before the first recording' }
    [void]$ui.Invoke($null, @('ja'))
    Test-Recording @($greeting) 'ko' @('안녕하세요')
    $engine = $preload.GetAwaiter().GetResult()
    if (!$engine.LastRun -or $service.Engines[0] -ne 'cohere') { throw 'First recording did not use the preloaded model' }
    'PASS  first recording uses the preloaded model'
    Test-Recording @('fleurs-ja.wav') 'ja' @('インターネット', '検索')
    Test-Recording @('jfk.wav') 'en' @('fellow Americans', 'country')
    Test-Recording @($greeting) 'ko' @('안녕하세요')
    [void]$ui.Invoke($null, @('en'))
    Test-Recording @($greeting) 'ko' @('안녕하세요')
    Test-Recording @('fleurs-ja.wav') 'ja' @('インターネット', '検索')
    foreach ($case in @(
            @('fleurs-en.wav', 'en', 'communication'), @('fleurs-de.wav', 'de', 'Dinosaurier'), @('fleurs-fr.wav', 'fr', 'montagneux'),
            @('fleurs-es.wav', 'es', 'cantidad', 'funeral'), @('vi-short.wav', 'vi', 'Dragon'),
            @('ko-short.wav', 'ko', '마리'), @('zh-short.wav', 'zh', '核电站'), @('ar-short.wav', 'ar', 'النوم'))) {
        Test-Recording @($case[0]) $case[1] @($case[2..($case.Count - 1)])
    }
    # Language and script only.
    Test-Recording @('fleurs-zh.wav') 'zh'
    Test-Recording @('german.wav') 'de'
    # Longer than one 30 s window: check output across boundaries in both modes.
    Test-Recording @('ja-long.wav', 'fleurs-ja.wav') 'ja' @('インターネット')
    Test-Recording @($greeting, 'ko-long.wav', 'ko-short.wav') 'ko' @('안녕하세요', '마리')
    Test-Recording @('zh-long.wav', 'zh-short.wav') 'zh' @('核电站')
    Test-Recording @('ar-long.wav') 'ar'
    foreach ($clip in $ExtraClips) { Test-Recording @((Resolve-Path -LiteralPath $clip).Path) '' -ReportOnly }

    Test-Recording @('ja-long.wav', 'fleurs-ja.wav') 'ja' @('インターネット') -Requested ja
    $quiet = $engine.Transcribe([single[]]::new(16000), (New-Recording ''), [Threading.CancellationToken]::None)
    if ($quiet -or $engine.LastRun) { throw 'Silence should not start inference' }
    'PASS  silence skipped'

    # Explicit spoken language: fixed for that recording only, no identification, auto stays the default.
    Test-Recording @($greeting) 'ko' @('안녕하세요') -Requested ko
    foreach ($clip in $ExtraClips) { Test-Recording @((Resolve-Path -LiteralPath $clip).Path) 'ko' -Requested ko }
    Test-Recording @('fleurs-ja.wav') 'ja' @('インターネット', '検索') -Requested ja
    Test-Recording @('jfk.wav') 'en' @('fellow Americans', 'country') -Requested en
    Test-Recording @('fleurs-de.wav') 'de' @('Dinosaurier') -Requested de
    Test-Recording @($greeting) 'ko' @('안녕하세요')

    # Rejected input on recorded speech: languages the recognizer doesn't write, malformed codes, and non-finite
    # samples fail loudly.
    $jfk = Read-Pcm (Join-Path $SamplesDirectory 'jfk.wav')
    $speech = [single[]]::new($jfk.Length / 2)
    for ($i = 0; $i -lt $speech.Length; $i++) { $speech[$i] = [BitConverter]::ToInt16($jfk, 2 * $i) / 32768.0 }
    foreach ($code in 'ru', 'uk', 'id', 'yue', 'xx', 'KO', ' ko', 'jpn') {
        try { [void]$engine.Transcribe($speech, (New-Recording $code), [Threading.CancellationToken]::None); $script:failures++; "FAIL  speech language '$code' was accepted" }
        catch [ArgumentException] { "PASS  speech language '$code' rejected" }
    }
    foreach ($bad in [single]::NaN, [single]::PositiveInfinity) {
        $samples = $speech.Clone(); $samples[100] = $bad
        try { [void]$engine.Transcribe($samples, (New-Recording ''), [Threading.CancellationToken]::None); $script:failures++; "FAIL  $bad sample was accepted" }
        catch [ArgumentException] { "PASS  $bad sample rejected" }
    }

    # The engine offers exactly the recognizer's languages.
    $offered = $product.GetType('KoeType.MultilingualRecognizer', $true).GetMethod('ReadSupportedLanguages',
        [Reflection.BindingFlags]'Static,Public,NonPublic').Invoke($null, [object[]]@([string](Join-Path $app 'native'), [string](Join-Path $app 'models')))
    $want = 'ar de el en es fr it ja ko nl pl pt vi zh'
    if ((@($offered) -join ' ') -eq $want) { "PASS  speech languages: $want" } else { $script:failures++; "FAIL  speech languages: $(@($offered) -join ' ')" }
} finally { $service.Dispose() }
if ($script:failures) { throw "$($script:failures) case(s) failed." }
