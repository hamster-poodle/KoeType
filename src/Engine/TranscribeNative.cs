using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace KoeType
{
    /// <summary>
    /// transcribe.cpp v0.6.0 の C ABI（include/transcribe.h, abihash bbf5386cbd965136）に対する最小限の呼出し層。
    /// DLL はプロセス内で一度だけ絶対パスから読み込み、解放しない（ggml のバックエンド登録はプロセス全体の状態のため）。
    /// </summary>
    internal static unsafe class TranscribeNative
    {
        public const string ExpectedVersion = "0.6.0";
        public const string ExpectedHeaderHash = "bbf5386cbd965136";

        public const int StatusOk = 0;
        public const int StatusAborted = 13;
        public const int StatusOutputTruncated = 18;
        public const int StatusOutputRepetition = 19;

        public const int BackendCpu = 1;
        public const uint BackendMaskCpu = 0x00000001u;
        public const int TaskTranscribe = 0;
        public const int TimestampsNone = 0;
        public const int TranscriptStyleClean = 2;
        public const uint RoleAsr = 1u;
        public const int FeatureCancellation = 3;
        public const int FeatureTranscriptStyle = 11;

        private const int AbiModelLoadParams = 0;
        private const int AbiSessionParams = 1;
        private const int AbiRunParams = 2;
        private const int AbiCapabilities = 4;
        private const int AbiToken = 8;
        private const int AbiBackendInitParams = 15;
        private const int AbiLangIdInfo = 19;
        private const int AbiLangIdSessionParams = 20;
        private const int AbiLangIdParams = 21;
        private const int AbiLangIdResult = 22;
        private const int AbiLangIdCandidate = 23;
        public const uint RoleLangId = 1u << 2;

        [StructLayout(LayoutKind.Sequential)]
        public struct LangIdInfo
        {
            public ulong StructSize;
            public int SampleRate;
            public int NLabels;
            public int MinAudioMs;
            public int MaxAudioMs;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct LangIdSessionParams
        {
            public ulong StructSize;
            public int NThreads;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct LangIdParams
        {
            public ulong StructSize;
            public byte** Allowed;
            public int NAllowed;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct LangIdResult
        {
            public ulong StructSize;
            public int NCandidates;
            public float AllowedMass;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct LangIdCandidate
        {
            public ulong StructSize;
            public int Index;
            public byte* Code;
            public byte* Name;
            public float P;
            public float Logit;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct ModelLoadParams
        {
            public ulong StructSize;
            public int Backend;
            public IntPtr Device;
            public byte NoMmap;
            public byte MetadataOnly;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct SessionParams
        {
            public ulong StructSize;
            public int NThreads;
            public int KvType;
            public int NCtx;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct RunParams
        {
            public ulong StructSize;
            public int Task;
            public int Timestamps;
            public int Pnc;
            public int Itn;
            public int Diarize;
            public byte* Language;
            public byte* TargetLanguage;
            public byte KeepSpecialTags;
            public IntPtr Family;
            public int SpecKDrafts;
            public IntPtr Vocabulary;
            public int NVocabulary;
            public byte* Prompt;
            public byte* Prefix;
            public int TranscriptStyle;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct Capabilities
        {
            public ulong StructSize;
            public int NativeSampleRate;
            public int NLanguages;
            public byte** Languages;
            public int MaxTimestampKind;
            public byte SupportsLanguageDetect;
            public byte SupportsTranslate;
            public byte SupportsStreaming;
            public byte SupportsSpecDecode;
            public long MaxAudioMs;
            public int NTranslateTargetLanguages;
            public byte** TranslateTargetLanguages;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct Token
        {
            public ulong StructSize;
            public int Id;
            public float P;
            public long T0Ms;
            public long T1Ms;
            public int SegIndex;
            public int WordIndex;
            public byte* Text;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct BackendInitParams
        {
            public ulong StructSize;
            public byte* ArtifactDir;
            public uint AllowedBackends;
        }

        public static delegate* unmanaged[Cdecl]<int, byte*> StatusString;
        public static delegate* unmanaged[Cdecl]<byte*> Version;
        public static delegate* unmanaged[Cdecl]<int, nuint> AbiStructSize;
        public static delegate* unmanaged[Cdecl]<int, nuint> AbiStructAlign;
        public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, void> LogSet;
        public static delegate* unmanaged[Cdecl]<BackendInitParams*, void> BackendInitParamsInit;
        public static delegate* unmanaged[Cdecl]<BackendInitParams*, int> InitBackendsEx;
        public static delegate* unmanaged[Cdecl]<int, byte> BackendAvailable;
        public static delegate* unmanaged[Cdecl]<ModelLoadParams*, void> ModelLoadParamsInit;
        public static delegate* unmanaged[Cdecl]<SessionParams*, void> SessionParamsInit;
        public static delegate* unmanaged[Cdecl]<RunParams*, void> RunParamsInit;
        public static delegate* unmanaged[Cdecl]<Capabilities*, void> CapabilitiesInit;
        public static delegate* unmanaged[Cdecl]<byte*, ModelLoadParams*, IntPtr*, int> ModelLoadFile;
        public static delegate* unmanaged[Cdecl]<IntPtr, void> ModelFree;
        public static delegate* unmanaged[Cdecl]<IntPtr, uint> ModelRoles;
        public static delegate* unmanaged[Cdecl]<IntPtr, Capabilities*, int> ModelGetCapabilities;
        public static delegate* unmanaged[Cdecl]<IntPtr, int, byte> ModelSupports;
        public static delegate* unmanaged[Cdecl]<IntPtr, byte*> ModelArchString;
        public static delegate* unmanaged[Cdecl]<IntPtr, byte*> ModelBackend;
        public static delegate* unmanaged[Cdecl]<IntPtr, SessionParams*, IntPtr*, int> SessionInit;
        public static delegate* unmanaged[Cdecl]<IntPtr, void> SessionFree;
        public static delegate* unmanaged[Cdecl]<IntPtr, float*, int, RunParams*, int> Run;
        public static delegate* unmanaged[Cdecl]<IntPtr, delegate* unmanaged[Cdecl]<IntPtr, byte>, IntPtr, void> SetAbortCallback;
        public static delegate* unmanaged[Cdecl]<IntPtr, byte> WasAborted;
        public static delegate* unmanaged[Cdecl]<IntPtr, byte*> FullText;
        public static delegate* unmanaged[Cdecl]<IntPtr, byte*> DetectedLanguage;
        public static delegate* unmanaged[Cdecl]<Token*, void> TokenInit;
        public static delegate* unmanaged[Cdecl]<IntPtr, int> NTokens;
        public static delegate* unmanaged[Cdecl]<IntPtr, int, Token*, int> GetToken;
        public static delegate* unmanaged[Cdecl]<LangIdInfo*, void> LangIdInfoInit;
        public static delegate* unmanaged[Cdecl]<LangIdSessionParams*, void> LangIdSessionParamsInit;
        public static delegate* unmanaged[Cdecl]<LangIdParams*, void> LangIdParamsInit;
        public static delegate* unmanaged[Cdecl]<LangIdResult*, void> LangIdResultInit;
        public static delegate* unmanaged[Cdecl]<LangIdCandidate*, void> LangIdCandidateInit;
        public static delegate* unmanaged[Cdecl]<IntPtr, LangIdInfo*, int> LangIdGetInfo;
        public static delegate* unmanaged[Cdecl]<IntPtr, LangIdSessionParams*, IntPtr*, int> LangIdSessionInit;
        public static delegate* unmanaged[Cdecl]<IntPtr, void> LangIdSessionFree;
        public static delegate* unmanaged[Cdecl]<IntPtr, delegate* unmanaged[Cdecl]<IntPtr, byte>, IntPtr, void> LangIdSetAbortCallback;
        public static delegate* unmanaged[Cdecl]<IntPtr, float*, int, LangIdParams*, int> LangIdRun;
        public static delegate* unmanaged[Cdecl]<IntPtr, LangIdResult*, int> LangIdGetResult;
        public static delegate* unmanaged[Cdecl]<IntPtr, int, LangIdCandidate*, int> LangIdGetCandidate;

        private static readonly object Gate = new object();
        private static string? s_loadedDirectory;

        /// <summary>
        /// 指定フォルダの公式配布物を読み込み、CPU バックエンドだけを登録する。プロセス内で最初の 1 回だけ実処理を行う。
        /// </summary>
        public static void EnsureLoaded(string nativeDirectory)
        {
            string directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(nativeDirectory));
            lock (Gate)
            {
                if (s_loadedDirectory != null)
                {
                    if (!string.Equals(s_loadedDirectory, directory, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidOperationException(
                            $"音声認識ライブラリは既に別のフォルダ（{s_loadedDirectory}）から読み込まれています。同じプロセスで別のフォルダ（{directory}）は使えません。");
                    }
                    return;
                }

                VerifyContract(directory);
                IntPtr library = LoadLibraries(directory);
                BindExports(library);
                VerifyAbi();

                // ログ設定はモデル読込み前に一度だけ（ヘッダーのスレッド契約）。コールバックは静的メソッドでプロセス存続中有効。
                LogSet((IntPtr)(delegate* unmanaged[Cdecl]<int, byte*, IntPtr, void>)&OnLog, IntPtr.Zero);

                BackendInitParams init;
                BackendInitParamsInit(&init);
                init.AllowedBackends = BackendMaskCpu;
                byte[] dir = Utf8(directory);
                int status;
                fixed (byte* p = dir)
                {
                    init.ArtifactDir = p;
                    status = InitBackendsEx(&init);
                }
                if (status != StatusOk)
                {
                    throw new TranscribeException(status, $"CPU 計算バックエンド（ggml-cpu-*.dll）を {directory} から登録できませんでした");
                }
                if (BackendAvailable(BackendCpu) == 0)
                {
                    throw new InvalidOperationException($"CPU 計算バックエンドが登録されていません。{directory} に ggml-cpu-*.dll があるか確認してください。");
                }

                s_loadedDirectory = directory;
            }
        }

        private static void VerifyContract(string directory)
        {
            string contractPath = Path.Combine(directory, "contract.json");
            if (!File.Exists(contractPath))
            {
                throw new FileNotFoundException($"音声認識ライブラリの契約ファイルが見つかりません: {contractPath}", contractPath);
            }
            string? version;
            string? hash;
            try
            {
                using JsonDocument doc = JsonDocument.Parse(File.ReadAllBytes(contractPath));
                version = doc.RootElement.GetProperty("version").GetString();
                hash = doc.RootElement.GetProperty("header_hash").GetString();
            }
            catch (Exception ex) when (ex is JsonException || ex is KeyNotFoundException || ex is InvalidOperationException)
            {
                throw new InvalidDataException($"音声認識ライブラリの契約ファイルを読み取れません: {contractPath}", ex);
            }
            if (version != ExpectedVersion || hash != ExpectedHeaderHash)
            {
                throw new InvalidOperationException(
                    $"音声認識ライブラリの版が対応外です（version={version}, header_hash={hash}）。transcribe.cpp {ExpectedVersion}（header_hash={ExpectedHeaderHash}）の公式配布物を {directory} に置いてください。");
            }
        }

        private static IntPtr LoadLibraries(string directory)
        {
            // 絶対パス指定の LoadLibraryEx（LOAD_WITH_ALTERED_SEARCH_PATH）で依存 DLL を同じフォルダから解決させる。
            // 依存側を先に読み込んでおき、作業フォルダや PATH 上の同名 DLL を拾わないようにする。
            IntPtr library = IntPtr.Zero;
            string[] files = OperatingSystem.IsMacOS()
                ? new[] { "libggml-base.dylib", "libggml.dylib", "libtranscribe.dylib" }
                : new[] { "ggml-base.dll", "ggml.dll", "transcribe.dll" };
            foreach (string name in files)
            {
                string path = Path.Combine(directory, name);
                if (!File.Exists(path))
                {
                    throw new FileNotFoundException($"音声認識ライブラリのファイルが見つかりません: {path}", path);
                }
                try
                {
                    library = NativeLibrary.Load(path);
                }
                catch (Exception ex) when (ex is DllNotFoundException || ex is BadImageFormatException)
                {
                    throw new InvalidOperationException($"音声認識ライブラリを読み込めませんでした: {path}（x64 版か、Visual C++ ランタイムが入っているか確認してください）", ex);
                }
            }
            return library;
        }

        private static void BindExports(IntPtr lib)
        {
            StatusString = (delegate* unmanaged[Cdecl]<int, byte*>)Export(lib, "transcribe_status_string");
            Version = (delegate* unmanaged[Cdecl]<byte*>)Export(lib, "transcribe_version");
            AbiStructSize = (delegate* unmanaged[Cdecl]<int, nuint>)Export(lib, "transcribe_abi_struct_size");
            AbiStructAlign = (delegate* unmanaged[Cdecl]<int, nuint>)Export(lib, "transcribe_abi_struct_align");
            LogSet = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, void>)Export(lib, "transcribe_log_set");
            BackendInitParamsInit = (delegate* unmanaged[Cdecl]<BackendInitParams*, void>)Export(lib, "transcribe_backend_init_params_init");
            InitBackendsEx = (delegate* unmanaged[Cdecl]<BackendInitParams*, int>)Export(lib, "transcribe_init_backends_ex");
            BackendAvailable = (delegate* unmanaged[Cdecl]<int, byte>)Export(lib, "transcribe_backend_available");
            ModelLoadParamsInit = (delegate* unmanaged[Cdecl]<ModelLoadParams*, void>)Export(lib, "transcribe_model_load_params_init");
            SessionParamsInit = (delegate* unmanaged[Cdecl]<SessionParams*, void>)Export(lib, "transcribe_session_params_init");
            RunParamsInit = (delegate* unmanaged[Cdecl]<RunParams*, void>)Export(lib, "transcribe_run_params_init");
            CapabilitiesInit = (delegate* unmanaged[Cdecl]<Capabilities*, void>)Export(lib, "transcribe_capabilities_init");
            ModelLoadFile = (delegate* unmanaged[Cdecl]<byte*, ModelLoadParams*, IntPtr*, int>)Export(lib, "transcribe_model_load_file");
            ModelFree = (delegate* unmanaged[Cdecl]<IntPtr, void>)Export(lib, "transcribe_model_free");
            ModelRoles = (delegate* unmanaged[Cdecl]<IntPtr, uint>)Export(lib, "transcribe_model_roles");
            ModelGetCapabilities = (delegate* unmanaged[Cdecl]<IntPtr, Capabilities*, int>)Export(lib, "transcribe_model_get_capabilities");
            ModelSupports = (delegate* unmanaged[Cdecl]<IntPtr, int, byte>)Export(lib, "transcribe_model_supports");
            ModelArchString = (delegate* unmanaged[Cdecl]<IntPtr, byte*>)Export(lib, "transcribe_model_arch_string");
            ModelBackend = (delegate* unmanaged[Cdecl]<IntPtr, byte*>)Export(lib, "transcribe_model_backend");
            SessionInit = (delegate* unmanaged[Cdecl]<IntPtr, SessionParams*, IntPtr*, int>)Export(lib, "transcribe_session_init");
            SessionFree = (delegate* unmanaged[Cdecl]<IntPtr, void>)Export(lib, "transcribe_session_free");
            Run = (delegate* unmanaged[Cdecl]<IntPtr, float*, int, RunParams*, int>)Export(lib, "transcribe_run");
            SetAbortCallback = (delegate* unmanaged[Cdecl]<IntPtr, delegate* unmanaged[Cdecl]<IntPtr, byte>, IntPtr, void>)Export(lib, "transcribe_set_abort_callback");
            WasAborted = (delegate* unmanaged[Cdecl]<IntPtr, byte>)Export(lib, "transcribe_was_aborted");
            FullText = (delegate* unmanaged[Cdecl]<IntPtr, byte*>)Export(lib, "transcribe_full_text");
            DetectedLanguage = (delegate* unmanaged[Cdecl]<IntPtr, byte*>)Export(lib, "transcribe_detected_language");
            TokenInit = (delegate* unmanaged[Cdecl]<Token*, void>)Export(lib, "transcribe_token_init");
            NTokens = (delegate* unmanaged[Cdecl]<IntPtr, int>)Export(lib, "transcribe_n_tokens");
            GetToken = (delegate* unmanaged[Cdecl]<IntPtr, int, Token*, int>)Export(lib, "transcribe_get_token");
            LangIdInfoInit = (delegate* unmanaged[Cdecl]<LangIdInfo*, void>)Export(lib, "transcribe_langid_info_init");
            LangIdSessionParamsInit = (delegate* unmanaged[Cdecl]<LangIdSessionParams*, void>)Export(lib, "transcribe_langid_session_params_init");
            LangIdParamsInit = (delegate* unmanaged[Cdecl]<LangIdParams*, void>)Export(lib, "transcribe_langid_params_init");
            LangIdResultInit = (delegate* unmanaged[Cdecl]<LangIdResult*, void>)Export(lib, "transcribe_langid_result_init");
            LangIdCandidateInit = (delegate* unmanaged[Cdecl]<LangIdCandidate*, void>)Export(lib, "transcribe_langid_candidate_init");
            LangIdGetInfo = (delegate* unmanaged[Cdecl]<IntPtr, LangIdInfo*, int>)Export(lib, "transcribe_langid_get_info");
            LangIdSessionInit = (delegate* unmanaged[Cdecl]<IntPtr, LangIdSessionParams*, IntPtr*, int>)Export(lib, "transcribe_langid_session_init");
            LangIdSessionFree = (delegate* unmanaged[Cdecl]<IntPtr, void>)Export(lib, "transcribe_langid_session_free");
            LangIdSetAbortCallback = (delegate* unmanaged[Cdecl]<IntPtr, delegate* unmanaged[Cdecl]<IntPtr, byte>, IntPtr, void>)Export(lib, "transcribe_langid_set_abort_callback");
            LangIdRun = (delegate* unmanaged[Cdecl]<IntPtr, float*, int, LangIdParams*, int>)Export(lib, "transcribe_langid_run");
            LangIdGetResult = (delegate* unmanaged[Cdecl]<IntPtr, LangIdResult*, int>)Export(lib, "transcribe_langid_get_result");
            LangIdGetCandidate = (delegate* unmanaged[Cdecl]<IntPtr, int, LangIdCandidate*, int>)Export(lib, "transcribe_langid_get_candidate");
        }

        private static IntPtr Export(IntPtr lib, string name)
        {
            if (!NativeLibrary.TryGetExport(lib, name, out IntPtr address))
            {
                throw new EntryPointNotFoundException($"音声認識ライブラリに関数 {name} がありません。transcribe.cpp {ExpectedVersion} の公式配布物か確認してください。");
            }
            return address;
        }

        private static void VerifyAbi()
        {
            string version = FromUtf8(Version());
            if (version != ExpectedVersion)
            {
                throw new InvalidOperationException($"読み込んだ transcribe.dll の版が {version} です。{ExpectedVersion} が必要です。");
            }
            var mismatches = new List<string>();
            Check(AbiModelLoadParams, sizeof(ModelLoadParams), "transcribe_model_load_params", mismatches);
            Check(AbiSessionParams, sizeof(SessionParams), "transcribe_session_params", mismatches);
            Check(AbiRunParams, sizeof(RunParams), "transcribe_run_params", mismatches);
            Check(AbiCapabilities, sizeof(Capabilities), "transcribe_capabilities", mismatches);
            Check(AbiToken, sizeof(Token), "transcribe_token", mismatches);
            Check(AbiBackendInitParams, sizeof(BackendInitParams), "transcribe_backend_init_params", mismatches);
            Check(AbiLangIdInfo, sizeof(LangIdInfo), "transcribe_langid_info", mismatches);
            Check(AbiLangIdSessionParams, sizeof(LangIdSessionParams), "transcribe_langid_session_params", mismatches);
            Check(AbiLangIdParams, sizeof(LangIdParams), "transcribe_langid_params", mismatches);
            Check(AbiLangIdResult, sizeof(LangIdResult), "transcribe_langid_result", mismatches);
            Check(AbiLangIdCandidate, sizeof(LangIdCandidate), "transcribe_langid_candidate", mismatches);
            if (mismatches.Count > 0)
            {
                throw new InvalidOperationException("音声認識ライブラリと構造体の配置が一致しません（ABI 不整合）: " + string.Join("; ", mismatches));
            }
        }

        private static void Check(int id, int managedSize, string name, List<string> mismatches)
        {
            ulong size = AbiStructSize(id);
            ulong align = AbiStructAlign(id);
            if (size != (ulong)managedSize || align != 8)
            {
                mismatches.Add($"{name}: native size={size} align={align}, managed size={managedSize} align=8");
            }
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
        private static void OnLog(int level, byte* message, IntPtr userData)
        {
            // WARN(2) / ERROR(3) のみ。例外をネイティブ側へ漏らさない。
            if (level != 2 && level != 3)
            {
                return;
            }
            try
            {
                Trace.WriteLine("[transcribe] " + FromUtf8(message).TrimEnd());
            }
            catch
            {
            }
        }

        public static string StatusText(int status)
        {
            string native = StatusString != null ? FromUtf8(StatusString(status)) : "";
            string japanese = status switch
            {
                1 => "引数が不正です",
                2 => "未実装の機能です",
                3 => "ファイルが見つかりません",
                4 => "GGUF モデルファイルが壊れているか形式が違います",
                5 => "対応していないモデル構造です",
                6 => "対応していないモデルの種類です",
                7 => "メモリが不足しています",
                8 => "計算バックエンドでエラーが発生しました",
                10 => "対応していない言語です",
                11 => "対応していないタスクです",
                12 => "対応していないタイムスタンプ指定です",
                13 => "中断されました",
                14 => "構造体サイズが不正です（ABI 不整合）",
                17 => "音声が長すぎます",
                18 => "出力が上限に達し、文字起こしが途中で切れました",
                19 => "同じ出力の繰り返しを検出したため、文字起こしを途中で止めました",
                20 => "このモデルは音声認識に対応していません",
                21 => "音声が短すぎます",
                _ => "不明なエラーです",
            };
            return $"{japanese}（status={status}: {native}）";
        }

        public static byte[] Utf8(string value)
        {
            byte[] bytes = new byte[Encoding.UTF8.GetByteCount(value) + 1];
            Encoding.UTF8.GetBytes(value, 0, value.Length, bytes, 0);
            return bytes;
        }

        public static string FromUtf8(byte* value) => value == null ? string.Empty : Marshal.PtrToStringUTF8((IntPtr)value) ?? string.Empty;
    }

    /// <summary>transcribe.cpp が OK 以外の状態を返したことを表す。</summary>
    internal class TranscribeException : Exception
    {
        public TranscribeException(int status, string context)
            : base($"{context}: {TranscribeNative.StatusText(status)}")
        {
            Status = status;
        }

        public int Status { get; }
    }
}
