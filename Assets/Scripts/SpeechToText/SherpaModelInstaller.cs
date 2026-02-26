using System;
using System.Collections;
using System.IO;
using UnityEngine;
using UnityEngine.Networking;

namespace DialogFlow.SpeechToText
{
    /// <summary>
    /// Copies required sherpa-onnx model files from StreamingAssets into persistentDataPath.
    /// On Android/Quest, native plugins cannot reliably open StreamingAssets directly.
    /// </summary>
    public sealed class SherpaModelInstaller : MonoBehaviour
    {
        // Must match your folder under Assets/StreamingAssets/
        [SerializeField] private string modelRelativeDir = "sherpa-models/zipformer-en-2023-06-26";

        [Header("Model files (filenames only)")]
        [SerializeField] private string encoderFile = "encoder-epoch-99-avg-1-chunk-16-left-128.int8.onnx";
        [SerializeField] private string encoderFileFallback = "encoder-epoch-99-avg-1-chunk-16-left-128.onnx";
        [SerializeField] private string decoderFile = "decoder-epoch-99-avg-1-chunk-16-left-128.onnx";
        [SerializeField] private string decoderFileFallback = "decoder-epoch-99-avg-1-chunk-16-left-128.int8.onnx";
        [SerializeField] private string joinerFile = "joiner-epoch-99-avg-1-chunk-16-left-128.int8.onnx";
        [SerializeField] private string joinerFileFallback = "joiner-epoch-99-avg-1-chunk-16-left-128.onnx";
        [SerializeField] private string tokensFile = "tokens.txt";
        [SerializeField] private string bpeModelFile = "bpe.model";

        [SerializeField] private bool installOnStart = true;

        [Tooltip("If enabled, always re-copy model files from StreamingAssets even if they already exist in persistentDataPath. Useful after changing the copy strategy or model assets.")]
        [SerializeField] private bool forceReinstall = false;

        [Header("Debug")]
        [SerializeField] private bool verboseLogging = true;
        [SerializeField] private float progressLogIntervalSeconds = 0.75f;

        public bool IsReady { get; private set; }
        public string PersistentModelDirPath { get; private set; }

        // Canonical output filenames in persistentDataPath.
        // This avoids native-side guesswork about which variant was chosen.
        public string PersistentEncoderPath => string.IsNullOrEmpty(PersistentModelDirPath)
            ? string.Empty
            : Path.Combine(PersistentModelDirPath, "encoder.onnx");
        public string PersistentDecoderPath => string.IsNullOrEmpty(PersistentModelDirPath)
            ? string.Empty
            : Path.Combine(PersistentModelDirPath, "decoder.onnx");
        public string PersistentJoinerPath => string.IsNullOrEmpty(PersistentModelDirPath)
            ? string.Empty
            : Path.Combine(PersistentModelDirPath, "joiner.onnx");
        public string PersistentTokensPath => string.IsNullOrEmpty(PersistentModelDirPath)
            ? string.Empty
            : Path.Combine(PersistentModelDirPath, "tokens.txt");

        public string PersistentBpeModelPath => string.IsNullOrEmpty(PersistentModelDirPath)
            ? string.Empty
            : Path.Combine(PersistentModelDirPath, "bpe.model");

        public event Action<string> OnReady;
        public event Action<string> OnError;

        private Coroutine _installCoroutine;

        private void Start()
        {
            // On Android, avoid starting a large StreamingAssets->persistent copy from Start().
            // If this happens while the OS is showing the microphone permission dialog (or other
            // focus-stealing UI), Unity can hit pause timeouts and the app may get killed.
            // The SpeechToTextController explicitly calls BeginInstall() after it handles permissions.
#if UNITY_ANDROID && !UNITY_EDITOR
            if (installOnStart)
            {
                Debug.Log("[SherpaModelInstaller] installOnStart ignored on Android. BeginInstall() should be called by the controller.");
            }
#else
            if (installOnStart)
            {
                BeginInstall();
            }
#endif
        }

        public void BeginInstall()
        {
            if (_installCoroutine != null) return;

            if (verboseLogging)
            {
                Debug.Log($"[SherpaModelInstaller] BeginInstall() modelRelativeDir='{modelRelativeDir}'");
                Debug.Log($"[SherpaModelInstaller] streamingAssetsPath='{Application.streamingAssetsPath}'");
                Debug.Log($"[SherpaModelInstaller] persistentDataPath='{Application.persistentDataPath}'");
            }
            _installCoroutine = StartCoroutine(InstallCoroutine());
        }

        private IEnumerator InstallCoroutine()
        {
            IsReady = false;
            PersistentModelDirPath = Path.Combine(Application.persistentDataPath, modelRelativeDir);
            Directory.CreateDirectory(PersistentModelDirPath);

            if (verboseLogging)
            {
                Debug.Log($"[SherpaModelInstaller] Installing to '{PersistentModelDirPath}'");
            }

            if (!HasNonEmpty(encoderFile) || !HasNonEmpty(decoderFile) || !HasNonEmpty(joinerFile) || !HasNonEmpty(tokensFile))
            {
                Fail("One or more required model filenames are empty.");
                yield break;
            }

            yield return EnsureInstalled(new[] { encoderFile, encoderFileFallback }, PersistentEncoderPath, "encoder");
            if (_installCoroutine == null) yield break; // failed

            yield return EnsureInstalled(new[] { decoderFile, decoderFileFallback }, PersistentDecoderPath, "decoder");
            if (_installCoroutine == null) yield break; // failed

            yield return EnsureInstalled(new[] { joinerFile, joinerFileFallback }, PersistentJoinerPath, "joiner");
            if (_installCoroutine == null) yield break; // failed

            yield return EnsureInstalled(new[] { tokensFile }, PersistentTokensPath, "tokens");
            if (_installCoroutine == null) yield break; // failed

            // Zipformer models typically use SentencePiece BPE. Provide bpe.model when available.
            if (HasNonEmpty(bpeModelFile))
            {
                yield return EnsureInstalled(new[] { bpeModelFile }, PersistentBpeModelPath, "bpe.model");
                if (_installCoroutine == null) yield break; // failed
            }

            if (verboseLogging)
            {
                LogFile("encoder", PersistentEncoderPath);
                LogFile("decoder", PersistentDecoderPath);
                LogFile("joiner", PersistentJoinerPath);
                LogFile("tokens", PersistentTokensPath);
                if (HasNonEmpty(bpeModelFile))
                {
                    LogFile("bpe.model", PersistentBpeModelPath);
                }
            }

            IsReady = true;
            OnReady?.Invoke(PersistentModelDirPath);
            _installCoroutine = null;
        }

        private IEnumerator EnsureInstalled(string[] candidateSourceFiles, string dstPath, string label)
        {
            if (!forceReinstall && File.Exists(dstPath) && new FileInfo(dstPath).Length > 0)
            {
                yield break;
            }

            if (forceReinstall)
            {
                try { if (File.Exists(dstPath)) File.Delete(dstPath); } catch { }
            }

            // Important on Android: model files can be very large (hundreds of MB).
            // Do NOT use DownloadHandlerBuffer; it loads the entire file into RAM and can freeze/ANR.
            string lastError = null;

            foreach (string fileName in candidateSourceFiles)
            {
                if (!HasNonEmpty(fileName)) continue;

                if (verboseLogging)
                {
                    Debug.Log($"[SherpaModelInstaller] Installing {label}: '{fileName}' -> '{dstPath}'");
                }

                string srcUrl = CombineStreamingAssetsUrl(modelRelativeDir, fileName);

                if (verboseLogging)
                {
                    Debug.Log($"[SherpaModelInstaller] Source URL: {srcUrl}");
                }

                string tmpPath = dstPath + ".tmp";
                try
                {
                    if (File.Exists(tmpPath)) File.Delete(tmpPath);
                }
                catch { }
                using (var req = UnityWebRequest.Get(srcUrl))
                {
                    // IMPORTANT: Use DownloadHandlerFile so we don't load large models into RAM.
                    // This also avoids subtle corruption risks from JNI array marshaling.
                    req.downloadHandler = new DownloadHandlerFile(tmpPath) { removeFileOnAbort = true };
                    req.timeout = 0; // no timeout; large files can take time on slower storage

                    var op = req.SendWebRequest();
                    float nextLogT = Time.realtimeSinceStartup + progressLogIntervalSeconds;
                    while (!op.isDone)
                    {
                        if (verboseLogging && Time.realtimeSinceStartup >= nextLogT)
                        {
                            nextLogT = Time.realtimeSinceStartup + progressLogIntervalSeconds;
                            Debug.Log($"[SherpaModelInstaller] {label} download progress: {req.downloadProgress * 100f:0}% ({req.downloadedBytes / (1024f * 1024f):0.0} MB)");
                        }
                        yield return null;
                    }

                    if (req.result != UnityWebRequest.Result.Success)
                    {
                        lastError = $"{req.result} (HTTP {req.responseCode}) {req.error}";
                        if (verboseLogging)
                        {
                            Debug.LogWarning($"[SherpaModelInstaller] {label} failed: {lastError}");
                        }
                        continue;
                    }
                }

                // Validate + commit the temp file
                try
                {
                    if (!File.Exists(tmpPath) || new FileInfo(tmpPath).Length == 0)
                    {
                        lastError = "File was empty";
                        try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
                        continue;
                    }

                    if (File.Exists(dstPath)) File.Delete(dstPath);
                    File.Move(tmpPath, dstPath);

                    if (verboseLogging)
                    {
                        LogFile(label, dstPath);
                    }
                }
                catch (Exception e)
                {
                    Fail($"Failed to install {label} file '{dstPath}': {e.Message}");
                    yield break;
                }

                yield break;
            }

            string tried = string.Join(", ", candidateSourceFiles);
            Fail($"Failed to read StreamingAssets {label} file. Tried: [{tried}] under '{modelRelativeDir}'. Last error: {lastError}");
        }

        private static bool HasNonEmpty(string s) => !string.IsNullOrWhiteSpace(s);

        private void Fail(string message)
        {
            Debug.LogError($"[SherpaModelInstaller] {message}");
            OnError?.Invoke(message);
            _installCoroutine = null;
        }

        private static void LogFile(string label, string path)
        {
            try
            {
                var fi = new FileInfo(path);
                Debug.Log($"[SherpaModelInstaller] Installed {label}: '{path}' ({fi.Length / (1024f * 1024f):0.0} MB)");
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[SherpaModelInstaller] Installed {label}: '{path}' (size unknown: {e.Message})");
            }
        }

        private static string CombineStreamingAssetsUrl(string relativeDir, string fileName)
        {
            // Application.streamingAssetsPath is:
            // - Android: "jar:file://...!/assets"
            // - Editor/Desktop: absolute filesystem path
            // UnityWebRequest supports both when formatted as a URL.

            string basePath = Application.streamingAssetsPath;
            string combinedPath = Path.Combine(basePath, relativeDir, fileName);
            combinedPath = combinedPath.Replace("\\", "/");

            if (combinedPath.StartsWith("jar:", StringComparison.OrdinalIgnoreCase) ||
                combinedPath.StartsWith("http", StringComparison.OrdinalIgnoreCase) ||
                combinedPath.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
            {
                return combinedPath;
            }

            return "file://" + combinedPath;
        }
    }
}
