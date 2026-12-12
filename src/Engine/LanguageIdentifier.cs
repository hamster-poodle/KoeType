using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;

namespace KoeType
{
    /// <summary>
    /// VoxLingua107 ECAPA-TDNN（transcribe.cpp の LANGID 役割）で、音声だけから話された言語を判定する。
    /// 107 言語すべてを候補にし、UI・キーボード・OS の言語は使わない。直列化され、Dispose は実行中の判定を中断する。
    /// </summary>
    internal sealed unsafe class LanguageIdentifier : IDisposable
    {
        private readonly object _runGate = new object();
        private readonly object _disposeGate = new object();
        private IntPtr _model;
        private IntPtr _session;
        private int* _abortFlag;
        private volatile bool _disposed;

        public LanguageIdentifier(string nativeDirectory, string modelPath)
        {
            string fullModelPath = Path.GetFullPath(modelPath);
            if (!File.Exists(fullModelPath))
            {
                throw new FileNotFoundException($"言語判定モデルが見つかりません: {fullModelPath}", fullModelPath);
            }
            TranscribeNative.EnsureLoaded(nativeDirectory);
            try
            {
                Open(fullModelPath);
            }
            catch
            {
                Release();
                GC.SuppressFinalize(this);
                throw;
            }
        }

        ~LanguageIdentifier()
        {
            Release();
        }

        public int LabelCount { get; private set; }

        /// <summary>判定に必要な最短の音声長（サンプル数）。これより短い音声は Identify できない。</summary>
        public int MinSamples { get; private set; }

        /// <summary>
        /// 最も確からしい言語から順に、上位 count 件の（言語コード, 確率）を返す。確率は全ラベルの softmax。
        /// </summary>
        public (string Code, float P)[] Identify(float[] samples, int count, CancellationToken cancellation) =>
            Identify(samples, count, null, cancellation).Ranked;

        /// <summary>
        /// allowed の言語だけを候補にして判定する（null は全ラベル）。確率は allowed 内の softmax、
        /// AllowedMass は全ラベルの softmax のうち allowed に入る割合（低ければ allowed 外の言語らしい）。
        /// </summary>
        public ((string Code, float P)[] Ranked, float AllowedMass) Identify(float[] samples, int count, string[]? allowed, CancellationToken cancellation)
        {
            ArgumentNullException.ThrowIfNull(samples);
            cancellation.ThrowIfCancellationRequested();
            if (samples.Length < MinSamples)
            {
                throw new ArgumentException("言語判定には音声が短すぎます。", nameof(samples));
            }
            if (allowed is { Length: 0 })
            {
                throw new ArgumentException("判定候補の言語が空です。", nameof(allowed));
            }
            // 候補コードの UTF-8 をネイティブ側へ渡す間だけ固定する。
            byte[][] codes = allowed == null ? Array.Empty<byte[]>() : Array.ConvertAll(allowed, TranscribeNative.Utf8);
            var handles = new GCHandle[codes.Length];
            byte** list = stackalloc byte*[Math.Max(1, codes.Length)];
            try
            {
                for (int i = 0; i < codes.Length; i++)
                {
                    handles[i] = GCHandle.Alloc(codes[i], GCHandleType.Pinned);
                    list[i] = (byte*)handles[i].AddrOfPinnedObject();
                }
                TranscribeNative.LangIdParams run;
                TranscribeNative.LangIdParamsInit(&run);
                run.Allowed = allowed == null ? null : list;
                run.NAllowed = codes.Length;
                return Run(samples, count, &run, cancellation);
            }
            finally
            {
                foreach (GCHandle handle in handles)
                {
                    if (handle.IsAllocated)
                    {
                        handle.Free();
                    }
                }
            }
        }

        private ((string Code, float P)[] Ranked, float AllowedMass) Run(float[] samples, int count, TranscribeNative.LangIdParams* run, CancellationToken cancellation)
        {
            lock (_runGate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                Interlocked.Exchange(ref *_abortFlag, 0);
                ObjectDisposedException.ThrowIf(_disposed, this);
                using CancellationTokenRegistration registration = cancellation.Register(static state =>
                {
                    ((LanguageIdentifier)state!).RequestAbort();
                }, this);
                cancellation.ThrowIfCancellationRequested();

                int status;
                fixed (float* pcm = samples)
                {
                    status = TranscribeNative.LangIdRun(_session, pcm, samples.Length, run);
                }
                if (status == TranscribeNative.StatusAborted)
                {
                    cancellation.ThrowIfCancellationRequested();
                    ObjectDisposedException.ThrowIf(_disposed, this);
                    throw new OperationCanceledException("言語判定が中断されました。");
                }
                if (status != TranscribeNative.StatusOk)
                {
                    throw new TranscribeException(status, "言語判定に失敗しました");
                }

                TranscribeNative.LangIdResult result;
                TranscribeNative.LangIdResultInit(&result);
                Check(TranscribeNative.LangIdGetResult(_session, &result));
                var ranked = new (string, float)[Math.Clamp(count, 0, result.NCandidates)];
                for (int i = 0; i < ranked.Length; i++)
                {
                    TranscribeNative.LangIdCandidate candidate;
                    TranscribeNative.LangIdCandidateInit(&candidate);
                    Check(TranscribeNative.LangIdGetCandidate(_session, i, &candidate));
                    ranked[i] = (TranscribeNative.FromUtf8(candidate.Code), candidate.P);
                }
                return (ranked, result.AllowedMass);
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
                RequestAbort();
                lock (_runGate)
                {
                    Release();
                }
            }
            GC.SuppressFinalize(this);
        }

        private static void Check(int status)
        {
            if (status != TranscribeNative.StatusOk)
            {
                throw new TranscribeException(status, "言語判定の結果を読み取れませんでした");
            }
        }

        private void Open(string fullModelPath)
        {
            TranscribeNative.ModelLoadParams load;
            TranscribeNative.ModelLoadParamsInit(&load);
            load.Backend = TranscribeNative.BackendCpu;
            byte[] path = TranscribeNative.Utf8(fullModelPath);
            IntPtr model = IntPtr.Zero;
            int status;
            fixed (byte* p = path)
            {
                status = TranscribeNative.ModelLoadFile(p, &load, &model);
            }
            if (status != TranscribeNative.StatusOk)
            {
                throw new TranscribeException(status, $"言語判定モデルを読み込めませんでした（{fullModelPath}）");
            }
            _model = model;
            if ((TranscribeNative.ModelRoles(_model) & TranscribeNative.RoleLangId) == 0)
            {
                throw new InvalidOperationException($"言語判定モデルではありません: {fullModelPath}");
            }

            TranscribeNative.LangIdInfo info;
            TranscribeNative.LangIdInfoInit(&info);
            Check(TranscribeNative.LangIdGetInfo(_model, &info));
            if (info.SampleRate != 16000 || info.NLabels < 2)
            {
                throw new InvalidOperationException($"言語判定モデルの形式が想定と違います（{info.SampleRate} Hz, {info.NLabels} 言語）。");
            }
            LabelCount = info.NLabels;
            MinSamples = (int)((long)info.MinAudioMs * info.SampleRate / 1000);

            TranscribeNative.LangIdSessionParams sessionParams;
            TranscribeNative.LangIdSessionParamsInit(&sessionParams);
            sessionParams.NThreads = LocalRecognizer.ChooseThreadCount();
            IntPtr session = IntPtr.Zero;
            status = TranscribeNative.LangIdSessionInit(_model, &sessionParams, &session);
            if (status != TranscribeNative.StatusOk)
            {
                throw new TranscribeException(status, "言語判定セッションを作成できませんでした");
            }
            _session = session;
            _abortFlag = (int*)NativeMemory.AllocZeroed(sizeof(int));
            TranscribeNative.LangIdSetAbortCallback(_session, &ShouldAbort, (IntPtr)_abortFlag);
        }

        private void RequestAbort()
        {
            int* flag = _abortFlag;
            if (flag != null)
            {
                Volatile.Write(ref *flag, 1);
            }
        }

        private void Release()
        {
            if (_session != IntPtr.Zero)
            {
                TranscribeNative.LangIdSessionFree(_session);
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
    }
}
