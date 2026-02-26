using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Scripting;

namespace DialogFlow.SpeechToText
{
    [Preserve]
    public sealed class SherpaOnnxRecognizer : ISpeechRecognizer
    {
        private const string SherpaLibName = "sherpa-onnx-c-api";

        private readonly List<IntPtr> _allocatedStrings = new List<IntPtr>();

        private IntPtr _recognizer;
        private IntPtr _stream;
        private bool _nativeAvailable;
        private string _lastText;
        private string _pendingFinal;

        public bool IsAvailable => _nativeAvailable && _recognizer != IntPtr.Zero && _stream != IntPtr.Zero;

        private SherpaOnnxRecognizer() { }

        /// <summary>
        /// Preloads the native sherpa-onnx library on the Unity main thread.
        ///
        /// On some Unity/Android setups, the first DllImport call from a worker thread can trigger
        /// Unity's Java-side plugin loader and fail with a ClassLoader-related exception.
        /// Call this once on the main thread before starting background initialization.
        /// </summary>
        public static void PreloadNativeLibrary()
        {
            try
            {
                string ver = Marshal.PtrToStringAnsi(SherpaOnnxGetVersionStr()) ?? "(unknown)";
                string sha = Marshal.PtrToStringAnsi(SherpaOnnxGetGitSha1()) ?? "(unknown)";
                Debug.Log($"[SherpaOnnxRecognizer] Preloaded native lib. sherpa-onnx version={ver} sha={sha}");
            }
            catch (DllNotFoundException e)
            {
                Debug.LogError($"[SherpaOnnxRecognizer] Native lib preload failed (DllNotFound): {e.Message}");
            }
            catch (EntryPointNotFoundException e)
            {
                Debug.LogError($"[SherpaOnnxRecognizer] Native lib preload failed (EntryPointNotFound): {e.Message}");
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[SherpaOnnxRecognizer] Native lib preload failed: {e.Message}");
            }
        }

        public static ISpeechRecognizer CreateOrNull(string modelDir)
        {
            if (string.IsNullOrWhiteSpace(modelDir))
            {
                return new NullSpeechRecognizer();
            }

            // Canonical names written by SherpaModelInstaller.
            string encoder = Path.Combine(modelDir, "encoder.onnx");
            string decoder = Path.Combine(modelDir, "decoder.onnx");
            string joiner = Path.Combine(modelDir, "joiner.onnx");
            string tokens = Path.Combine(modelDir, "tokens.txt");
            string bpeModel = Path.Combine(modelDir, "bpe.model");

            return CreateOrNull(encoder, decoder, joiner, tokens, bpeModel, enableNativeDebugLogs: Debug.isDebugBuild);
        }

        // Thread-friendly overload: call this from a worker thread without touching UnityEngine globals.
        public static ISpeechRecognizer CreateOrNull(string modelDir, bool enableNativeDebugLogs)
        {
            if (string.IsNullOrWhiteSpace(modelDir))
            {
                return new NullSpeechRecognizer();
            }

            string encoder = Path.Combine(modelDir, "encoder.onnx");
            string decoder = Path.Combine(modelDir, "decoder.onnx");
            string joiner = Path.Combine(modelDir, "joiner.onnx");
            string tokens = Path.Combine(modelDir, "tokens.txt");
            string bpeModel = Path.Combine(modelDir, "bpe.model");

            // On Android devices, using a single thread for ORT initialization is often the most stable.
            // We can revisit this after init is reliable.
#if UNITY_ANDROID && !UNITY_EDITOR
            int numThreads = 1;
#else
            int numThreads = 2;
#endif

            return CreateOrNull(encoder, decoder, joiner, tokens, bpeModel, numThreads: numThreads, enableEndpoint: true, enableNativeDebugLogs: enableNativeDebugLogs);
        }

        public static ISpeechRecognizer CreateOrNull(
            string encoderPath,
            string decoderPath,
            string joinerPath,
            string tokensPath,
            string bpeModelPath,
            int numThreads = 2,
            bool enableEndpoint = true,
            bool enableNativeDebugLogs = false)
        {
            var recognizer = new SherpaOnnxRecognizer();
            try
            {
                try
                {
                    // Trigger native load early and log version info.
                    string ver = Marshal.PtrToStringAnsi(SherpaOnnxGetVersionStr()) ?? "(unknown)";
                    string sha = Marshal.PtrToStringAnsi(SherpaOnnxGetGitSha1()) ?? "(unknown)";
                    Debug.Log($"[SherpaOnnxRecognizer] sherpa-onnx version={ver} sha={sha}");
                }
                catch (Exception e)
                {
                    Debug.LogWarning($"[SherpaOnnxRecognizer] Version query failed (native not loaded yet?): {e.Message}");
                }

                if (!HasFile(encoderPath) || !HasFile(decoderPath) || !HasFile(joinerPath) || !HasFile(tokensPath))
                {
                    Debug.LogError("SherpaOnnxRecognizer: One or more model files are missing. " +
                                   $"encoder='{encoderPath}', decoder='{decoderPath}', joiner='{joinerPath}', tokens='{tokensPath}'");
                    recognizer.Dispose();
                    return new NullSpeechRecognizer();
                }

                Debug.Log("[SherpaOnnxRecognizer] Creating online recognizer...");

                SherpaOnnxOnlineRecognizerConfig config = recognizer.BuildConfig(
                    encoderPath,
                    decoderPath,
                    joinerPath,
                    tokensPath,
                    bpeModelPath,
                    numThreads,
                    enableEndpoint,
                    enableNativeDebugLogs);

                recognizer._recognizer = SherpaOnnxCreateOnlineRecognizer(ref config);

                // Some devices/ORT builds can be picky about thread settings; try a conservative fallback.
                if (recognizer._recognizer == IntPtr.Zero && numThreads != 1)
                {
                    Debug.LogWarning("[SherpaOnnxRecognizer] CreateOnlineRecognizer returned NULL. Retrying with num_threads=1...");
                    // Free old config strings then rebuild a minimal config.
                    recognizer.FreeAllocatedStrings();
                    config = recognizer.BuildConfig(
                        encoderPath,
                        decoderPath,
                        joinerPath,
                        tokensPath,
                        bpeModelPath,
                        1,
                        enableEndpoint,
                        enableNativeDebugLogs);
                    recognizer._recognizer = SherpaOnnxCreateOnlineRecognizer(ref config);
                }

                recognizer._nativeAvailable = recognizer._recognizer != IntPtr.Zero;

                if (recognizer._nativeAvailable)
                {
                    Debug.Log("[SherpaOnnxRecognizer] Creating online stream...");
                    recognizer._stream = SherpaOnnxCreateOnlineStream(recognizer._recognizer);
                }

                recognizer._nativeAvailable = recognizer._nativeAvailable && recognizer._stream != IntPtr.Zero;

                if (!recognizer._nativeAvailable)
                {
                    recognizer.LogCreateFailureDiagnostics(encoderPath, decoderPath, joinerPath, tokensPath, bpeModelPath, numThreads, enableNativeDebugLogs);
                    recognizer.Dispose();
                    return new NullSpeechRecognizer();
                }

                return recognizer;
            }
            catch (DllNotFoundException)
            {
                return new NullSpeechRecognizer();
            }
            catch (EntryPointNotFoundException)
            {
                return new NullSpeechRecognizer();
            }
            catch (Exception e)
            {
                Debug.LogWarning($"SherpaOnnxRecognizer init failed: {e.Message}");
                return new NullSpeechRecognizer();
            }
        }

        private void LogCreateFailureDiagnostics(
            string encoderPath,
            string decoderPath,
            string joinerPath,
            string tokensPath,
            string bpeModelPath,
            int requestedNumThreads,
            bool enableNativeDebugLogs)
        {
            try
            {
                Debug.LogError("[SherpaOnnxRecognizer] Native recognizer init failed (CreateOnlineRecognizer or CreateOnlineStream returned NULL).");
                Debug.LogError($"[SherpaOnnxRecognizer] Paths: encoder='{encoderPath}', decoder='{decoderPath}', joiner='{joinerPath}', tokens='{tokensPath}', bpe='{bpeModelPath}'");
                Debug.LogError($"[SherpaOnnxRecognizer] Requested num_threads={requestedNumThreads}, enable_native_debug={enableNativeDebugLogs}");

                // Compare managed file checks vs native checks.
                Debug.LogError($"[SherpaOnnxRecognizer] Managed exists: enc={HasFile(encoderPath)}, dec={HasFile(decoderPath)}, join={HasFile(joinerPath)}, tok={HasFile(tokensPath)}, bpe={HasFile(bpeModelPath)}");

                int nEnc = SherpaOnnxFileExistsSafe(encoderPath);
                int nDec = SherpaOnnxFileExistsSafe(decoderPath);
                int nJoin = SherpaOnnxFileExistsSafe(joinerPath);
                int nTok = SherpaOnnxFileExistsSafe(tokensPath);
                int nBpe = SherpaOnnxFileExistsSafe(bpeModelPath);
                Debug.LogError($"[SherpaOnnxRecognizer] Native SherpaOnnxFileExists: enc={nEnc}, dec={nDec}, join={nJoin}, tok={nTok}, bpe={nBpe}");

                Debug.LogError($"[SherpaOnnxRecognizer] Sizes(bytes): enc={TryGetFileSize(encoderPath)}, dec={TryGetFileSize(decoderPath)}, join={TryGetFileSize(joinerPath)}, tok={TryGetFileSize(tokensPath)}, bpe={TryGetFileSize(bpeModelPath)}");
                Debug.LogError("[SherpaOnnxRecognizer] If Native exists=1 but create is NULL, check logcat for onnxruntime/model load errors (missing ops, incompatible model, missing .so dependency)." );
            }
            catch { }
        }

        private static long TryGetFileSize(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return -1;
            try
            {
                var fi = new FileInfo(path);
                return fi.Exists ? fi.Length : -1;
            }
            catch
            {
                return -1;
            }
        }

        private int SherpaOnnxFileExistsSafe(string path)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(path)) return 0;
                IntPtr p = AllocCString(path);
                return SherpaOnnxFileExists(p);
            }
            catch
            {
                return 0;
            }
        }

        private void FreeAllocatedStrings()
        {
            foreach (var p in _allocatedStrings)
            {
                if (p != IntPtr.Zero)
                {
                    try { Marshal.FreeHGlobal(p); }
                    catch { }
                }
            }
            _allocatedStrings.Clear();
        }

        public void ResetStream()
        {
            if (!IsAvailable) return;
            SherpaOnnxOnlineStreamReset(_recognizer, _stream);
            _pendingFinal = null;
            _lastText = string.Empty;
        }

        public void AcceptWaveform(float[] samples16kMono)
        {
            if (!IsAvailable) return;
            if (samples16kMono == null || samples16kMono.Length == 0) return;

            SherpaOnnxOnlineStreamAcceptWaveform(_stream, 16000, samples16kMono, samples16kMono.Length);

            // Keep per-call decode work bounded to avoid long main-thread stalls.
            // If the stream remains ready, we'll decode more on subsequent calls.
            const int maxDecodeIterationsPerAccept = 2;
            int iterations = 0;
            while (iterations < maxDecodeIterationsPerAccept && SherpaOnnxIsOnlineStreamReady(_recognizer, _stream) != 0)
            {
                SherpaOnnxDecodeOnlineStream(_recognizer, _stream);
                iterations++;
            }

            _lastText = ReadResultTextAndFree(_recognizer, _stream);

            if (SherpaOnnxOnlineStreamIsEndpoint(_recognizer, _stream) != 0)
            {
                if (!string.IsNullOrWhiteSpace(_lastText))
                {
                    _pendingFinal = _lastText;
                }

                SherpaOnnxOnlineStreamReset(_recognizer, _stream);
                _lastText = string.Empty;
            }
        }

        public string GetPartialText()
        {
            if (!IsAvailable) return string.Empty;
            return _lastText ?? string.Empty;
        }

        public bool TryGetFinalText(out string finalText)
        {
            if (!string.IsNullOrEmpty(_pendingFinal))
            {
                finalText = _pendingFinal;
                _pendingFinal = null;
                return true;
            }

            finalText = string.Empty;
            return false;
        }

        public bool IsEndpoint()
        {
            if (!IsAvailable) return false;
            return SherpaOnnxOnlineStreamIsEndpoint(_recognizer, _stream) != 0;
        }

        public void Dispose()
        {
            if (_stream != IntPtr.Zero)
            {
                try { SherpaOnnxDestroyOnlineStream(_stream); }
                catch { }
            }
            _stream = IntPtr.Zero;

            if (_recognizer != IntPtr.Zero)
            {
                try { SherpaOnnxDestroyOnlineRecognizer(_recognizer); }
                catch { }
            }
            _recognizer = IntPtr.Zero;
            _nativeAvailable = false;

            FreeAllocatedStrings();
        }

        private static bool HasFile(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            try { return File.Exists(path) && new FileInfo(path).Length > 0; }
            catch { return false; }
        }

        private SherpaOnnxOnlineRecognizerConfig BuildConfig(
            string encoderPath,
            string decoderPath,
            string joinerPath,
            string tokensPath,
            string bpeModelPath,
            int numThreads,
            bool enableEndpoint,
            bool enableNativeDebugLogs)
        {
            var config = new SherpaOnnxOnlineRecognizerConfig();

            config.feat_config.sample_rate = 16000;
            config.feat_config.feature_dim = 80;

            config.model_config.transducer.encoder = AllocCString(encoderPath);
            config.model_config.transducer.decoder = AllocCString(decoderPath);
            config.model_config.transducer.joiner = AllocCString(joinerPath);
            config.model_config.tokens = AllocCString(tokensPath);
            config.model_config.num_threads = ClampInt(numThreads, 1, 8);
            config.model_config.provider = AllocCString("cpu");
            // Enable native debug logs in development builds (helps diagnose ORT/model load failures).
            config.model_config.debug = enableNativeDebugLogs ? 1 : 0;
            // This model is a streaming transducer (zipformer encoder/decoder/joiner).
            // NOTE: Some exported English streaming packages use model_type=zipformer (not zipformer2).
            // Using the wrong model_type can crash native init due to missing metadata keys.
            config.model_config.model_type = AllocCString("zipformer");
            // Some English zipformer packages ship without bpe.model (tokens are plain characters).
            // If bpe.model is missing but we force modeling_unit=bpe, native config validation fails.
            bool hasBpeModel = HasFile(bpeModelPath);
            config.model_config.modeling_unit = hasBpeModel ? AllocCString("bpe") : AllocCString("char");
            config.model_config.bpe_vocab = hasBpeModel ? AllocCString(bpeModelPath) : IntPtr.Zero;
            config.model_config.tokens_buf = IntPtr.Zero;
            config.model_config.tokens_buf_size = 0;

            config.decoding_method = AllocCString("greedy_search");
            config.max_active_paths = 4;

            config.enable_endpoint = enableEndpoint ? 1 : 0;
            config.rule1_min_trailing_silence = 2.4f;
            config.rule2_min_trailing_silence = 1.2f;
            config.rule3_min_utterance_length = 20.0f;

            config.hotwords_file = IntPtr.Zero;
            config.hotwords_score = 0.0f;

            config.ctc_fst_decoder_config.graph = IntPtr.Zero;
            config.ctc_fst_decoder_config.max_active = 0;

            config.rule_fsts = IntPtr.Zero;
            config.rule_fars = IntPtr.Zero;
            config.blank_penalty = 0.0f;

            config.hotwords_buf = IntPtr.Zero;
            config.hotwords_buf_size = 0;

            config.hr.dict_dir = IntPtr.Zero;
            config.hr.lexicon = IntPtr.Zero;
            config.hr.rule_fsts = IntPtr.Zero;

            return config;
        }

        private static int ClampInt(int value, int min, int max)
        {
            if (value < min) return min;
            if (value > max) return max;
            return value;
        }

        private string ReadResultTextAndFree(IntPtr recognizer, IntPtr stream)
        {
            IntPtr resultPtr = SherpaOnnxGetOnlineStreamResult(recognizer, stream);
            if (resultPtr == IntPtr.Zero) return string.Empty;

            try
            {
                var result = Marshal.PtrToStructure<SherpaOnnxOnlineRecognizerResult>(resultPtr);
                return result.text == IntPtr.Zero ? string.Empty : (Marshal.PtrToStringAnsi(result.text) ?? string.Empty);
            }
            finally
            {
                try { SherpaOnnxDestroyOnlineRecognizerResult(resultPtr); }
                catch { }
            }
        }

        private IntPtr AllocCString(string s)
        {
            if (string.IsNullOrEmpty(s)) return IntPtr.Zero;
            IntPtr p = Marshal.StringToHGlobalAnsi(s);
            _allocatedStrings.Add(p);
            return p;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SherpaOnnxOnlineTransducerModelConfig
        {
            public IntPtr encoder;
            public IntPtr decoder;
            public IntPtr joiner;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SherpaOnnxOnlineParaformerModelConfig
        {
            public IntPtr encoder;
            public IntPtr decoder;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SherpaOnnxOnlineZipformer2CtcModelConfig
        {
            public IntPtr model;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SherpaOnnxOnlineNemoCtcModelConfig
        {
            public IntPtr model;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SherpaOnnxOnlineToneCtcModelConfig
        {
            public IntPtr model;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SherpaOnnxOnlineModelConfig
        {
            public SherpaOnnxOnlineTransducerModelConfig transducer;
            public SherpaOnnxOnlineParaformerModelConfig paraformer;
            public SherpaOnnxOnlineZipformer2CtcModelConfig zipformer2_ctc;
            public IntPtr tokens;
            public int num_threads;
            public IntPtr provider;
            public int debug;
            public IntPtr model_type;
            public IntPtr modeling_unit;
            public IntPtr bpe_vocab;
            public IntPtr tokens_buf;
            public int tokens_buf_size;
            public SherpaOnnxOnlineNemoCtcModelConfig nemo_ctc;
            public SherpaOnnxOnlineToneCtcModelConfig t_one_ctc;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SherpaOnnxFeatureConfig
        {
            public int sample_rate;
            public int feature_dim;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SherpaOnnxOnlineCtcFstDecoderConfig
        {
            public IntPtr graph;
            public int max_active;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SherpaOnnxHomophoneReplacerConfig
        {
            public IntPtr dict_dir;
            public IntPtr lexicon;
            public IntPtr rule_fsts;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SherpaOnnxOnlineRecognizerConfig
        {
            public SherpaOnnxFeatureConfig feat_config;
            public SherpaOnnxOnlineModelConfig model_config;
            public IntPtr decoding_method;
            public int max_active_paths;
            public int enable_endpoint;
            public float rule1_min_trailing_silence;
            public float rule2_min_trailing_silence;
            public float rule3_min_utterance_length;
            public IntPtr hotwords_file;
            public float hotwords_score;
            public SherpaOnnxOnlineCtcFstDecoderConfig ctc_fst_decoder_config;
            public IntPtr rule_fsts;
            public IntPtr rule_fars;
            public float blank_penalty;
            public IntPtr hotwords_buf;
            public int hotwords_buf_size;
            public SherpaOnnxHomophoneReplacerConfig hr;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SherpaOnnxOnlineRecognizerResult
        {
            public IntPtr text;
            public IntPtr tokens;
            public IntPtr tokens_arr;
            public IntPtr timestamps;
            public int count;
            public IntPtr json;
        }

        [DllImport(SherpaLibName, CallingConvention = CallingConvention.Cdecl)]
        [Preserve]
        private static extern IntPtr SherpaOnnxGetVersionStr();

        [DllImport(SherpaLibName, CallingConvention = CallingConvention.Cdecl)]
        [Preserve]
        private static extern IntPtr SherpaOnnxGetGitSha1();

        [DllImport(SherpaLibName, CallingConvention = CallingConvention.Cdecl)]
        [Preserve]
        private static extern int SherpaOnnxFileExists(IntPtr filename);

        [DllImport(SherpaLibName, CallingConvention = CallingConvention.Cdecl)]
        [Preserve]
        private static extern IntPtr SherpaOnnxCreateOnlineRecognizer(ref SherpaOnnxOnlineRecognizerConfig config);

        [DllImport(SherpaLibName, CallingConvention = CallingConvention.Cdecl)]
        [Preserve]
        private static extern void SherpaOnnxDestroyOnlineRecognizer(IntPtr recognizer);

        [DllImport(SherpaLibName, CallingConvention = CallingConvention.Cdecl)]
        [Preserve]
        private static extern IntPtr SherpaOnnxCreateOnlineStream(IntPtr recognizer);

        [DllImport(SherpaLibName, CallingConvention = CallingConvention.Cdecl)]
        [Preserve]
        private static extern void SherpaOnnxDestroyOnlineStream(IntPtr stream);

        [DllImport(SherpaLibName, CallingConvention = CallingConvention.Cdecl)]
        [Preserve]
        private static extern void SherpaOnnxOnlineStreamAcceptWaveform(IntPtr stream, int sample_rate, float[] samples, int n);

        [DllImport(SherpaLibName, CallingConvention = CallingConvention.Cdecl)]
        [Preserve]
        private static extern int SherpaOnnxIsOnlineStreamReady(IntPtr recognizer, IntPtr stream);

        [DllImport(SherpaLibName, CallingConvention = CallingConvention.Cdecl)]
        [Preserve]
        private static extern void SherpaOnnxDecodeOnlineStream(IntPtr recognizer, IntPtr stream);

        [DllImport(SherpaLibName, CallingConvention = CallingConvention.Cdecl)]
        [Preserve]
        private static extern IntPtr SherpaOnnxGetOnlineStreamResult(IntPtr recognizer, IntPtr stream);

        [DllImport(SherpaLibName, CallingConvention = CallingConvention.Cdecl)]
        [Preserve]
        private static extern void SherpaOnnxDestroyOnlineRecognizerResult(IntPtr result);

        [DllImport(SherpaLibName, CallingConvention = CallingConvention.Cdecl)]
        [Preserve]
        private static extern void SherpaOnnxOnlineStreamReset(IntPtr recognizer, IntPtr stream);

        [DllImport(SherpaLibName, CallingConvention = CallingConvention.Cdecl)]
        [Preserve]
        private static extern int SherpaOnnxOnlineStreamIsEndpoint(IntPtr recognizer, IntPtr stream);
    }
}
