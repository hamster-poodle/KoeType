using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;

namespace KoeType
{
    /// <summary>
    /// 多言語の Cohere Transcribe 2.0（transcribe.cpp, GGUF, cohere_v2）を CPU だけで実行する音声認識器。
    /// 言語を指定するとその言語の文字で（翻訳せずに）文字起こしし、null ならモデル自身の判定に任せる。
    /// UI や Windows の言語は使わない。
    /// 入力は 16 kHz モノラル float32（-1..1）。Transcribe は直列化され、Dispose は実行中の認識を中断してから解放する。
    /// </summary>
    internal sealed unsafe class LocalRecognizer : IDisposable
    {
        private readonly object _runGate = new object();
        private readonly object _disposeGate = new object();
        private IntPtr _model;
        private IntPtr _session;
        // abort コールバックの user_data。ネイティブ側から読むため固定アドレスのネイティブメモリに置く。
        private int* _abortFlag;
        private volatile bool _disposed;

        public LocalRecognizer(string nativeDirectory, string modelPath)
        {
            if (string.IsNullOrWhiteSpace(nativeDirectory))
            {
                throw new ArgumentException("音声認識ライブラリのフォルダが指定されていません。", nameof(nativeDirectory));
            }
            if (string.IsNullOrWhiteSpace(modelPath))
            {
                throw new ArgumentException("音声認識モデルのパスが指定されていません。", nameof(modelPath));
            }
            string fullModelPath = Path.GetFullPath(modelPath);
            if (!File.Exists(fullModelPath))
            {
                throw new FileNotFoundException($"音声認識モデルが見つかりません: {fullModelPath}", fullModelPath);
            }

            TranscribeNative.EnsureLoaded(nativeDirectory);

            try
            {
                LoadModel(fullModelPath);
                VerifyModel(fullModelPath);
                CreateSession();
            }
            catch
            {
                Release();
                GC.SuppressFinalize(this);
                throw;
            }
        }

        ~LocalRecognizer()
        {
            Release();
        }

        public int ThreadCount { get; private set; }

        /// <summary>モデルが自動判定できる言語の数。</summary>
        public int LanguageCount { get; private set; }

        /// <summary>直前の Transcribe でモデルが判定した言語コード（"ko", "ja" など）。報告しないモデルでは空。</summary>
        public string LastLanguage { get; private set; } = string.Empty;

        /// <summary>
        /// 直前の Transcribe の出力トークン確率の対数平均（0 に近いほどモデルが確からしいとした）。
        /// トークン確率を返さない場合は NaN。
        /// </summary>
        public double LastConfidence { get; private set; } = double.NaN;

        /// <summary>language に指定できる言語コード。</summary>
        public string[] Languages { get; private set; } = Array.Empty<string>();

        private bool _cleanStyle;

        public string Transcribe(float[] samples, CancellationToken cancellation) => Transcribe(samples, null, cancellation);

        /// <summary>language が null ならモデル自身が言語を判定する。指定時は Languages のいずれか。</summary>
        public string Transcribe(float[] samples, string? language, CancellationToken cancellation)
        {
            if (samples == null)
            {
                throw new ArgumentNullException(nameof(samples));
            }
            cancellation.ThrowIfCancellationRequested();
            if (samples.Length == 0)
            {
                return string.Empty;
            }
            for (int i = 0; i < samples.Length; i++)
            {
                if (!float.IsFinite(samples[i]))
                {
                    throw new ArgumentException($"音声データに数値でない値（NaN/無限大）が含まれています（位置 {i}）。", nameof(samples));
                }
            }

            lock (_runGate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                // 全フェンス付きで解除してから再確認し、直前の Dispose による中断要求を取りこぼさない。
                Interlocked.Exchange(ref *_abortFlag, 0);
                ObjectDisposedException.ThrowIf(_disposed, this);
                using CancellationTokenRegistration registration = cancellation.Register(static state =>
                {
                    ((LocalRecognizer)state!).RequestAbort();
                }, this);
                cancellation.ThrowIfCancellationRequested();

                TranscribeNative.RunParams run;
                TranscribeNative.RunParamsInit(&run);
                run.Task = TranscribeNative.TaskTranscribe;
                run.Timestamps = TranscribeNative.TimestampsNone;
                if (_cleanStyle)
                {
                    run.TranscriptStyle = TranscribeNative.TranscriptStyleClean;
                }
                // language = NULL は C ABI 上の自動判定指定。
                run.TargetLanguage = null;
                LastLanguage = string.Empty;
                LastConfidence = double.NaN;

                int status;
                string text;
                byte[]? code = language == null ? null : TranscribeNative.Utf8(language);
                fixed (byte* languageCode = code)
                fixed (float* pcm = samples)
                {
                    run.Language = languageCode;
                    status = TranscribeNative.Run(_session, pcm, samples.Length, &run);
                    // 結果文字列はセッション所有で次の run / free まで有効。ここで UTF-8 からコピーする。
                    text = TranscribeNative.FromUtf8(TranscribeNative.FullText(_session)).Trim();
                    LastLanguage = language ?? TranscribeNative.FromUtf8(TranscribeNative.DetectedLanguage(_session));
                    LastConfidence = MeanTokenLogP();
                }

                if (status == TranscribeNative.StatusOk)
                {
                    return text;
                }
                if (status == TranscribeNative.StatusAborted || TranscribeNative.WasAborted(_session) != 0)
                {
                    cancellation.ThrowIfCancellationRequested();
                    ObjectDisposedException.ThrowIf(_disposed, this);
                    throw new OperationCanceledException("音声認識が中断されました。");
                }
                if (status == TranscribeNative.StatusOutputTruncated || status == TranscribeNative.StatusOutputRepetition)
                {
                    throw new IncompleteTranscriptException(status, text);
                }
                throw new TranscribeException(status, "音声認識に失敗しました");
            }
        }

        public void Dispose()
        {
            lock (_disposeGate)
            {
                if (_disposed)
                {
                    return;
                }
                _disposed = true;
                // 実行中の run はデコード 1 ステップ以内に中断される（エンコーダー処理中は終了を待つ）。
                RequestAbort();
                lock (_runGate)
                {
                    Release();
                }
            }
            GC.SuppressFinalize(this);
        }

        /// <summary>
        /// モデルの重みを読まずに（GGUF のヘッダーだけで）、language に指定できる言語コードを返す。
        /// </summary>
        public static string[] ReadLanguages(string nativeDirectory, string modelPath)
        {
            string fullModelPath = Path.GetFullPath(modelPath);
            if (!File.Exists(fullModelPath))
            {
                throw new FileNotFoundException($"音声認識モデルが見つかりません: {fullModelPath}", fullModelPath);
            }
            TranscribeNative.EnsureLoaded(nativeDirectory);
            TranscribeNative.ModelLoadParams load;
            TranscribeNative.ModelLoadParamsInit(&load);
            load.Backend = TranscribeNative.BackendCpu;
            load.MetadataOnly = 1;
            byte[] path = TranscribeNative.Utf8(fullModelPath);
            IntPtr model = IntPtr.Zero;
            int status;
            fixed (byte* p = path)
            {
                status = TranscribeNative.ModelLoadFile(p, &load, &model);
            }
            if (status != TranscribeNative.StatusOk)
            {
                throw new TranscribeException(status, $"音声認識モデルの情報を読み込めませんでした（{fullModelPath}）");
            }
            try
            {
                TranscribeNative.Capabilities caps;
                TranscribeNative.CapabilitiesInit(&caps);
                status = TranscribeNative.ModelGetCapabilities(model, &caps);
                if (status != TranscribeNative.StatusOk)
                {
                    throw new TranscribeException(status, "音声認識モデルの機能情報を取得できませんでした");
                }
                return CopyLanguages(caps);
            }
            finally
            {
                TranscribeNative.ModelFree(model);
            }
        }

        private static string[] CopyLanguages(TranscribeNative.Capabilities caps)
        {
            var languages = new string[Math.Max(0, caps.NLanguages)];
            for (int i = 0; i < languages.Length; i++)
            {
                languages[i] = TranscribeNative.FromUtf8(caps.Languages[i]);
            }
            return languages;
        }

        private double MeanTokenLogP()
        {
            int n = TranscribeNative.NTokens(_session);
            double sum = 0;
            int count = 0;
            for (int i = 0; i < n; i++)
            {
                TranscribeNative.Token token;
                TranscribeNative.TokenInit(&token);
                if (TranscribeNative.GetToken(_session, i, &token) == TranscribeNative.StatusOk && float.IsFinite(token.P) && token.P > 0)
                {
                    sum += Math.Log(token.P);
                    count++;
                }
            }
            return count == 0 ? double.NaN : sum / count;
        }

        private void RequestAbort()
        {
            int* flag = _abortFlag;
            if (flag != null)
            {
                Volatile.Write(ref *flag, 1);
            }
        }

        private void LoadModel(string fullModelPath)
        {
            TranscribeNative.ModelLoadParams load;
            TranscribeNative.ModelLoadParamsInit(&load);
            load.Backend = TranscribeNative.BackendCpu;
            load.Device = IntPtr.Zero;
            // Keep weights in the recognizer instead of faulting them back from the model file during a decode.
            if (OperatingSystem.IsWindows()) load.NoMmap = 1;

            byte[] path = TranscribeNative.Utf8(fullModelPath);
            IntPtr model = IntPtr.Zero;
            int status;
            fixed (byte* p = path)
            {
                status = TranscribeNative.ModelLoadFile(p, &load, &model);
            }
            if (status != TranscribeNative.StatusOk)
            {
                throw new TranscribeException(status, $"音声認識モデルを読み込めませんでした（{fullModelPath}）");
            }
            _model = model;
        }

        private void VerifyModel(string fullModelPath)
        {
            string backend = TranscribeNative.FromUtf8(TranscribeNative.ModelBackend(_model));
            if (!string.Equals(backend, "cpu", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"音声認識モデルが CPU 以外（{backend}）に割り当てられました。");
            }
            string arch = TranscribeNative.FromUtf8(TranscribeNative.ModelArchString(_model));
            if ((TranscribeNative.ModelRoles(_model) & TranscribeNative.RoleAsr) == 0 || arch != "cohere_v2")
            {
                throw new InvalidOperationException($"対応する多言語音声認識モデルではありません（arch={arch}）: {fullModelPath}");
            }
            if (TranscribeNative.ModelSupports(_model, TranscribeNative.FeatureCancellation) == 0)
            {
                throw new InvalidOperationException("このモデルは認識の中断に対応していません。");
            }
            // clean 文体を持たないモデルに指定すると run が引数エラーになる。
            _cleanStyle = TranscribeNative.ModelSupports(_model, TranscribeNative.FeatureTranscriptStyle) != 0;

            TranscribeNative.Capabilities caps;
            TranscribeNative.CapabilitiesInit(&caps);
            int status = TranscribeNative.ModelGetCapabilities(_model, &caps);
            if (status != TranscribeNative.StatusOk)
            {
                throw new TranscribeException(status, "音声認識モデルの機能情報を取得できませんでした");
            }
            if (caps.NativeSampleRate != 16000)
            {
                throw new InvalidOperationException($"モデルの入力サンプリング周波数が 16000 Hz ではありません（{caps.NativeSampleRate} Hz）。");
            }
            if (caps.SupportsLanguageDetect == 0 || caps.NLanguages < 2)
            {
                throw new InvalidOperationException("このモデルは多言語の自動判定に対応していません。");
            }
            LanguageCount = caps.NLanguages;
            Languages = CopyLanguages(caps);
        }

        private void CreateSession()
        {
            ThreadCount = ChooseThreadCount();
            TranscribeNative.SessionParams sessionParams;
            TranscribeNative.SessionParamsInit(&sessionParams);
            sessionParams.NThreads = ThreadCount;

            IntPtr session = IntPtr.Zero;
            int status = TranscribeNative.SessionInit(_model, &sessionParams, &session);
            if (status != TranscribeNative.StatusOk)
            {
                throw new TranscribeException(status, "音声認識セッションを作成できませんでした");
            }
            _session = session;

            _abortFlag = (int*)NativeMemory.AllocZeroed(sizeof(int));
            TranscribeNative.SetAbortCallback(_session, &ShouldAbort, (IntPtr)_abortFlag);
        }

        private void Release()
        {
            // セッション → モデル → abort フラグの順（モデルは全セッションより長く生存させる）。
            if (_session != IntPtr.Zero)
            {
                TranscribeNative.SessionFree(_session);
                _session = IntPtr.Zero;
            }
            if (_model != IntPtr.Zero)
            {
                TranscribeNative.ModelFree(_model);
                _model = IntPtr.Zero;
            }
            if (_abortFlag != null)
            {
                NativeMemory.Free(_abortFlag);
                _abortFlag = null;
            }
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
        private static byte ShouldAbort(IntPtr userData) => Volatile.Read(ref *(int*)userData) != 0 ? (byte)1 : (byte)0;

        internal static int ChooseThreadCount()
        {
            // 大型の Windows CPU では認識に最大 16 コアを使い、論理 CPU の半分は他の処理に残す。
            int logical = Environment.ProcessorCount;
            int physical = OperatingSystem.IsWindows() ? CountPhysicalCores() : logical;
            int count = Math.Min(physical > 0 ? physical : logical, logical - 1);
            int limit = OperatingSystem.IsWindows() && physical > 8 ? Math.Clamp(logical / 2, 8, 16) : 8;
            return Math.Clamp(count, 1, limit);
        }

        private static int CountPhysicalCores()
        {
            const int RelationProcessorCore = 0;
            uint length = 0;
            GetLogicalProcessorInformationEx(RelationProcessorCore, null, ref length);
            if (length == 0)
            {
                return 0;
            }
            byte* buffer = (byte*)NativeMemory.Alloc(length);
            try
            {
                if (!GetLogicalProcessorInformationEx(RelationProcessorCore, buffer, ref length))
                {
                    return 0;
                }
                int cores = 0;
                for (uint offset = 0; offset < length;)
                {
                    uint size = *(uint*)(buffer + offset + 4);
                    if (size == 0)
                    {
                        break;
                    }
                    cores++;
                    offset += size;
                }
                return cores;
            }
            finally
            {
                NativeMemory.Free(buffer);
            }
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetLogicalProcessorInformationEx(int relationshipType, byte* buffer, ref uint returnedLength);
    }

    /// <summary>
    /// 認識が出力上限または繰返し検出で途中終了した。PartialText にそこまでの文字起こしが入る。
    /// </summary>
    internal sealed class IncompleteTranscriptException : TranscribeException
    {
        public IncompleteTranscriptException(int status, string partialText)
            : base(status, "文字起こしが最後まで完了しませんでした")
        {
            PartialText = partialText;
        }

        public string PartialText { get; }
    }
}
