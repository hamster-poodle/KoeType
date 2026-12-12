using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace KoeType
{
    /// <summary>
    /// 録音ごとに話された言語を音声だけから 1 つ決め、その言語の文字で（翻訳せずに）文字起こしする。
    /// UI・キーボード・OS の言語は使わず、言語は録音をまたいで引き継がない。
    /// 1. 録音の最初の窓（最大 30 秒）の発話全体を VoxLingua107 で判定する。候補は Cohere Transcribe 2.0 Nano が
    ///    認識できる言語だけに絞り、その中で最も確からしい言語を同じ録音の全窓に使う。
    /// 2. 全 107 言語の確率のうち候補に入る割合がごく小さい録音は、対応外の言語として別の言語に置き換えず拒否する。
    /// 3. 短い発話や確率の低い判定は外れうるため、Cohere が指定言語に反して別の対応言語の文字を書いたら、
    ///    その言語で認識し直して録音の言語にする。
    /// 4. 判定に足りない短い発話は Cohere 自身の判定に任せ、言語は次の窓で決める。
    /// </summary>
    internal sealed class MultilingualRecognizer : IDisposable
    {
        internal const string LanguageIdModel = "lang-id-voxlingua107-ecapa-Q8_0.gguf";
        internal const string FastModel = "cohere-transcribe-2.0-nano-Q8_0.gguf";

        // 実音声では対応言語の割合が 0.65 以上、対応外（ru/uk/id）は 0.001 未満だった。誤拒否を避けて低く置く。
        private const float MinAllowedMass = 0.01f;
        // これより短い発話か、確率がこれ未満の判定は外れうるとして、認識結果の文字で確かめる。
        private const float ConfidentP = 0.9f;
        private const int SampleRate = 16000;
        private const int ShortSpeechSamples = 4 * SampleRate;
        private const int Frame = SampleRate / 50; // 20 ms

        private readonly object _gate = new object();
        private readonly LanguageIdentifier _languageId;
        private readonly LocalRecognizer _fast;
        private readonly HashSet<string> _fastLanguages;
        private readonly string[] _candidates;
        private volatile bool _disposed;

        public MultilingualRecognizer(string nativeDirectory, string modelDirectory)
        {
            _languageId = new LanguageIdentifier(nativeDirectory, Path.Combine(modelDirectory, LanguageIdModel));
            try
            {
                _fast = new LocalRecognizer(nativeDirectory, Path.Combine(modelDirectory, FastModel));
            }
            catch
            {
                _languageId.Dispose();
                throw;
            }
            _fastLanguages = new HashSet<string>(_fast.Languages, StringComparer.Ordinal);
            _candidates = _fast.Languages;
        }

        /// <summary>
        /// 話し言葉として明示できる言語コード（同梱の認識モデルが受け付けるもの）。重みは読まずにヘッダーから求める。
        /// </summary>
        public static SortedSet<string> ReadSupportedLanguages(string nativeDirectory, string modelDirectory)
        {
            return new SortedSet<string>(LocalRecognizer.ReadLanguages(nativeDirectory, Path.Combine(modelDirectory, FastModel)), StringComparer.Ordinal);
        }

        /// <summary>直前の Transcribe の判定と認識の内訳（検証・診断用）。</summary>
        public RecognizedRun? LastRun { get; private set; }

        /// <summary>
        /// 録音 1 回分の窓を順に渡す。recording は録音ごとに新しく作り、同じ録音の窓には同じものを渡す。
        /// </summary>
        public string Transcribe(float[] samples, RecordingLanguage recording, CancellationToken cancellation)
        {
            ArgumentNullException.ThrowIfNull(samples);
            ArgumentNullException.ThrowIfNull(recording);
            for (int i = 0; i < samples.Length; i++)
            {
                if (!float.IsFinite(samples[i]))
                {
                    throw new ArgumentException($"音声データに数値でない値（NaN/無限大）が含まれています（位置 {i}）。", nameof(samples));
                }
            }
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                cancellation.ThrowIfCancellationRequested();
                LastRun = null;
                if (recording.Requested != null && recording.Language == null)
                {
                    // 明示された話し言葉は判定せずにそのまま使う。対応しない言語は別の言語に置き換えず拒否する。
                    if (!_fastLanguages.Contains(recording.Requested))
                    {
                        throw new ArgumentException($"話し言葉「{recording.Requested}」には対応していません。", nameof(recording));
                    }
                    recording.Language = recording.Requested;
                }
                (int start, int end) = SpeechBounds(samples);
                if (end <= start)
                {
                    return string.Empty;
                }

                string identified = string.Empty;
                float p = 0;
                bool unsure = false;
                if (recording.Language == null && end - start >= _languageId.MinSamples)
                {
                    // 発話の頭の一音でなく、窓内の発話全体（無音を除いた範囲）で判定する。
                    float[] speech = samples.AsSpan(start, end - start).ToArray();
                    var (top, mass) = _languageId.Identify(speech, 1, _candidates, cancellation);
                    if (mass < MinAllowedMass)
                    {
                        var heard = _languageId.Identify(speech, 1, cancellation);
                        throw new UnsupportedSpeechLanguageException(heard.Length > 0 ? heard[0].Code : string.Empty);
                    }
                    (identified, p) = top[0];
                    recording.Language = identified;
                    unsure = end - start < ShortSpeechSamples || p < ConfidentP;
                }

                // 判定に足りない短い発話（言語未決定）は Cohere 自身の判定に任せる。
                string? language = recording.Language;
                var watch = Stopwatch.StartNew();
                string text = _fast.Transcribe(samples, language, cancellation).Trim();
                if (unsure && language != null && ForeignScriptLanguage(text, language) is { } heardScript && _fastLanguages.Contains(heardScript))
                {
                    // 短い発話は VoxLingua107 が外しやすい（例：안녕하세요 を es 0.97）。そのとき Cohere は
                    // 指定言語に反して実際の言語の文字を混ぜる（「¿Andrán세요?」）。その文字の言語で認識し直し、録音の言語にする。
                    language = heardScript;
                    recording.Language = language;
                    text = _fast.Transcribe(samples, language, cancellation).Trim();
                }
                LastRun = new RecognizedRun(language ?? string.Empty, identified, p, "cohere",
                    (double)samples.Length / SampleRate, watch.ElapsedMilliseconds, text);
                return text;
            }
        }

        /// <summary>
        /// text の文字のうち、language では使わず 1 つの言語に限られる文字（ハングル→ko、かな→ja、漢字→zh、
        /// アラビア文字→ar、ギリシャ文字→el）が 2 文字以上かつ文字全体の 2 割以上あれば、その言語。なければ null。
        /// ラテン文字は言語を特定できないので数えるだけにする。
        /// </summary>
        internal static string? ForeignScriptLanguage(string text, string language)
        {
            int letters = 0, hangul = 0, kana = 0, han = 0, arabic = 0, greek = 0;
            foreach (char c in text)
            {
                if (!char.IsLetter(c))
                {
                    continue;
                }
                letters++;
                if (c is >= '\uAC00' and <= '\uD7A3' or >= '\u1100' and <= '\u11FF' or >= '\u3130' and <= '\u318F') hangul++;
                else if (c is >= '\u3040' and <= '\u30FF' or >= '\u31F0' and <= '\u31FF' or >= '\uFF66' and <= '\uFF9F') kana++;
                else if (c is >= '\u4E00' and <= '\u9FFF' or >= '\u3400' and <= '\u4DBF' or >= '\uF900' and <= '\uFAFF') han++;
                else if (c is >= '\u0600' and <= '\u06FF' or >= '\u0750' and <= '\u077F' or >= '\uFB50' and <= '\uFDFF' or >= '\uFE70' and <= '\uFEFF') arabic++;
                else if (c is >= '\u0370' and <= '\u03FF' or >= '\u1F00' and <= '\u1FFF') greek++;
            }
            // 漢字はかなと一緒なら日本語、単独なら中国語の文字とみなす。
            (string Code, int Count)[] scripts =
            {
                ("ko", hangul), ("ja", kana + (kana > 0 ? han : 0)), ("zh", kana > 0 ? 0 : han), ("ar", arabic), ("el", greek),
            };
            string? best = null;
            int bestCount = 0;
            foreach (var (code, count) in scripts)
            {
                bool own = code == language || (language == "ja" && code == "zh");
                if (!own && count > bestCount)
                {
                    (best, bestCount) = (code, count);
                }
            }
            return bestCount >= 2 && bestCount * 5 >= letters ? best : null;
        }

        /// <summary>最初と最後の有声フレーム（平均より 18 dB 下、16 bit 換算 RMS 48〜500 を超える 20 ms）の範囲。</summary>
        internal static (int Start, int End) SpeechBounds(float[] samples)
        {
            int n = samples.Length / Frame;
            if (n == 0)
            {
                return (0, 0);
            }
            double total = 0;
            for (int i = 0; i < n * Frame; i++)
            {
                total += (double)samples[i] * samples[i];
            }
            double quiet = Math.Clamp(total / (n * Frame) / 64, Math.Pow(48 / 32768.0, 2), Math.Pow(500 / 32768.0, 2)) * Frame;
            int first = -1, last = -1;
            for (int f = 0; f < n; f++)
            {
                double energy = 0;
                for (int i = f * Frame; i < (f + 1) * Frame; i++)
                {
                    energy += (double)samples[i] * samples[i];
                }
                if (energy > quiet)
                {
                    if (first < 0)
                    {
                        first = f;
                    }
                    last = f;
                }
            }
            if (first < 0)
            {
                return (0, 0);
            }
            // 子音の立上りと語尾を削らないよう前後 200 ms を含める。
            int start = Math.Max(0, (first - 10) * Frame);
            int end = Math.Min(samples.Length, (last + 11) * Frame);
            return (start, end);
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            Interlocked.MemoryBarrier();
            // 各認識器の Dispose は実行中の処理を中断してから解放する。
            _languageId.Dispose();
            _fast.Dispose();
        }
    }

    /// <summary>話された言語が認識モデルの対応言語でなかった。別の言語に置き換えて文字にはしない。</summary>
    internal sealed class UnsupportedSpeechLanguageException : InvalidOperationException
    {
        public UnsupportedSpeechLanguageException(string heardLanguage)
            : base("話した言語は音声入力に対応していません。")
        {
            HeardLanguage = heardLanguage;
        }

        /// <summary>言語判定（全 107 言語）で最も確からしかった言語コード（参考値）。</summary>
        public string HeardLanguage { get; }
    }

    /// <summary>1 回の録音で決めた話し言葉。録音ごとに新しく作る。</summary>
    internal sealed class RecordingLanguage
    {
        /// <summary>音声から自動判定する。</summary>
        public RecordingLanguage()
        {
        }

        /// <param name="requested">明示する話し言葉の言語コード（"ko" など）。null は音声からの自動判定。</param>
        public RecordingLanguage(string? requested)
        {
            Requested = requested;
        }

        /// <summary>録音開始時に明示された話し言葉（自動判定なら null）。録音中は変わらない。</summary>
        public string? Requested { get; }

        /// <summary>Cohere に指定する言語（未決定なら null）。</summary>
        public string? Language { get; set; }
    }

    internal sealed record RecognizedRun(string Language, string IdentifiedLanguage, float IdentifiedP, string Engine, double Seconds, long Milliseconds, string Text);
}
