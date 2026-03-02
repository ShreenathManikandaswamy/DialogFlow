using System;
using System.IO;
using System.Threading.Tasks;
using UnityEngine;

namespace DialogFlow.SpeechToText
{
    public sealed class SpeechToTextController : MonoBehaviour
    {
        [Header("Audio")]
        [SerializeField] private MicrophoneStream16k microphoneStream;

        [Header("Model (recommended on Android/Quest)")]
        [SerializeField] private SherpaModelInstaller modelInstaller;

        [Header("Endpointing")]
        [SerializeField] private float endpointSilenceSeconds = 0.6f;
        [SerializeField] private float vadSpeechThresholdRms = 0.02f;
        [SerializeField] private float vadHangoverSeconds = 0.15f;

        public event Action<string> OnPartial;
        public event Action<string> OnFinal;
        public event Action<string> OnStatus;

        public bool IsListening => _listeningEnabled;

        private ISpeechRecognizer _recognizer;
        private SimpleEnergyVad _vad;

        private Task<ISpeechRecognizer> _recognizerInitTask;
        private bool _recognizerInitAssigned;

        private bool _warnedUnavailable;

        private bool _inSpeech;
        private float _silenceAccum;
        private string _lastPartial;

        private bool _hasMicPermission;
        private bool _modelReady;
        private bool _micStarted;

        private bool _listeningEnabled = true;

        private string _lastStatus;

        private void Awake()
        {
            if (microphoneStream == null)
            {
                microphoneStream = GetComponent<MicrophoneStream16k>();
            }

            if (modelInstaller == null)
            {
                modelInstaller = GetComponent<SherpaModelInstaller>();
            }

            // Create the recognizer only after the model is installed.
            // (On Android/Quest, StreamingAssets is not a normal filesystem path.)
            if (modelInstaller == null)
            {
                Debug.LogWarning("No SherpaModelInstaller assigned. Speech recognizer will stay unavailable unless you create it with explicit model paths.");
                _recognizer = new NullSpeechRecognizer();
            }
            _vad = new SimpleEnergyVad(MicrophoneStream16k.TargetSampleRate, vadSpeechThresholdRms, vadHangoverSeconds);
        }

        private void Start()
        {
            StartCoroutine(BootstrapCoroutine());
        }

        private System.Collections.IEnumerator BootstrapCoroutine()
        {
            EmitStatus("Bootstrapping speech-to-text...");
#if UNITY_ANDROID && !UNITY_EDITOR
            _hasMicPermission = UnityEngine.Android.Permission.HasUserAuthorizedPermission(UnityEngine.Android.Permission.Microphone);
            if (!_hasMicPermission)
            {
                Debug.Log("[SpeechToTextController] Requesting microphone permission...");
                EmitStatus("Requesting microphone permission...");
                UnityEngine.Android.Permission.RequestUserPermission(UnityEngine.Android.Permission.Microphone);

                // Wait until the user responds (or the app is paused/resumed by the system UI).
                float deadline = Time.realtimeSinceStartup + 30f;
                while (Time.realtimeSinceStartup < deadline)
                {
                    _hasMicPermission = UnityEngine.Android.Permission.HasUserAuthorizedPermission(UnityEngine.Android.Permission.Microphone);
                    if (_hasMicPermission) break;
                    yield return null;
                }

                Debug.Log($"[SpeechToTextController] Microphone permission granted={_hasMicPermission}");
                EmitStatus(_hasMicPermission ? "Microphone permission granted" : "Microphone permission denied");
            }
#else
            _hasMicPermission = true;
#endif

            if (modelInstaller != null)
            {
                Debug.Log("[SpeechToTextController] Waiting for model install...");
                EmitStatus("Installing model (first run may take a while)...");
                modelInstaller.OnReady += OnModelReady;
                modelInstaller.OnError += OnModelError;

                if (modelInstaller.IsReady)
                {
                    OnModelReady(modelInstaller.PersistentModelDirPath);
                }
                else
                {
                    modelInstaller.BeginInstall();
                }
            }
            else
            {
                EmitStatus("Model installer missing - recognizer unavailable");
            }

            // Wait for recognizer to become available before starting the mic.
            while (true)
            {
                TryAssignRecognizerFromTask();

                if (_listeningEnabled && _hasMicPermission && !_micStarted && microphoneStream != null && _recognizer != null && _recognizer.IsAvailable)
                {
                    EmitStatus("Starting microphone...");
                    microphoneStream.StartMic();
                    _micStarted = microphoneStream.IsRunning;
                    Debug.Log($"[SpeechToTextController] Mic started={_micStarted}");
                    EmitStatus(_micStarted ? "Microphone started" : "Microphone failed to start");
                }

                yield return null;
            }
        }

        private void OnEnable()
        {
            if (microphoneStream != null)
            {
                microphoneStream.OnSamples16k += OnMicSamples;
            }
        }

        private void OnDisable()
        {
            if (microphoneStream != null)
            {
                microphoneStream.OnSamples16k -= OnMicSamples;
            }
        }

        private void OnDestroy()
        {
            if (modelInstaller != null)
            {
                modelInstaller.OnReady -= OnModelReady;
                modelInstaller.OnError -= OnModelError;
            }
            _recognizer?.Dispose();
            _recognizer = null;
        }

        private void OnModelReady(string persistentModelDir)
        {
            Debug.Log($"[SpeechToTextController] Model ready: '{persistentModelDir}'");
            _modelReady = true;
            EmitStatus("Model ready");
            LogFileIfExists("encoder", Path.Combine(persistentModelDir, "encoder.onnx"));
            LogFileIfExists("decoder", Path.Combine(persistentModelDir, "decoder.onnx"));
            LogFileIfExists("joiner", Path.Combine(persistentModelDir, "joiner.onnx"));
            LogFileIfExists("tokens", Path.Combine(persistentModelDir, "tokens.txt"));
            LogFileIfExists("bpe.model", Path.Combine(persistentModelDir, "bpe.model"));

            // Creating the native recognizer can take multiple seconds (model load + warmup).
            // Doing it on the Unity main thread can trigger an Android ANR/kill.
            if (_recognizer == null && _recognizerInitTask == null)
            {
                EmitStatus("Initializing recognizer (native)...");
                bool enableNativeDebug = Debug.isDebugBuild;

                // IMPORTANT (Android/Unity): Ensure the first touch of the native plugin happens on the Unity main thread.
                // Otherwise Unity may attempt to load the .so from a worker thread and fail with a Java ClassLoader NPE.
                SherpaOnnxRecognizer.PreloadNativeLibrary();

                _recognizerInitTask = Task.Run(() =>
                {
                    try
                    {
                        return SherpaOnnxRecognizer.CreateOrNull(persistentModelDir, enableNativeDebug);
                    }
                    catch (Exception e)
                    {
                        Debug.LogError($"[SpeechToTextController] Background recognizer init threw: {e}");
                        return (ISpeechRecognizer)new NullSpeechRecognizer();
                    }
                });
                _recognizerInitAssigned = false;
            }
        }

        private void OnModelError(string message)
        {
            Debug.LogError($"Model install failed: {message}");
            EmitStatus($"Model install failed: {message}");
        }

        private void EmitStatus(string message)
        {
            if (string.IsNullOrEmpty(message)) return;

            // Avoid spamming the UI/event stream with the same message every frame.
            if (string.Equals(_lastStatus, message, StringComparison.Ordinal)) return;
            _lastStatus = message;

            OnStatus?.Invoke(message);
        }

        private void TryAssignRecognizerFromTask()
        {
            if (_recognizerInitTask == null || _recognizerInitAssigned) return;
            if (!_recognizerInitTask.IsCompleted) return;

            _recognizerInitAssigned = true;

            try
            {
                _recognizer = _recognizerInitTask.Result;
                Debug.Log($"[SpeechToTextController] Recognizer available={_recognizer != null && _recognizer.IsAvailable}");
                EmitStatus(_recognizer != null && _recognizer.IsAvailable ? "Recognizer ready" : "Recognizer unavailable");
            }
            catch (Exception e)
            {
                Debug.LogError($"[SpeechToTextController] Recognizer init task failed: {e.Message}");
                EmitStatus("Recognizer init failed");
                _recognizer = new NullSpeechRecognizer();
            }
        }

        private void OnMicSamples(float[] samples16k)
        {
            if (!_listeningEnabled) return;

            // Assign recognizer once the background init finishes.
            TryAssignRecognizerFromTask();

            bool speech = _vad.IsSpeech(samples16k);

            if (speech)
            {
                _inSpeech = true;
                _silenceAccum = 0f;
            }
            else if (_inSpeech)
            {
                _silenceAccum += samples16k.Length / (float)MicrophoneStream16k.TargetSampleRate;
            }

            // Recognizer can be null while waiting for model install.
            if (_recognizer == null || !_recognizer.IsAvailable)
            {
                bool modelShouldBeReady = modelInstaller == null || modelInstaller.IsReady;
                if (modelShouldBeReady && !_warnedUnavailable)
                {
                    _warnedUnavailable = true;
                    Debug.LogWarning("Speech recognizer not available. Did you add the sherpa-onnx native libraries for this platform (libsherpa-onnx-c-api + onnxruntime)?");
                }
                return;
            }

            _recognizer.AcceptWaveform(samples16k);

            // NOTE: If the app crashes here, it's likely a native crash (missing dependency, OOM, etc.).
            // The logs from SherpaModelInstaller + SherpaOnnxRecognizer should pinpoint which stage.

            string partial = _recognizer.GetPartialText();
            if (!string.Equals(partial, _lastPartial, StringComparison.Ordinal))
            {
                _lastPartial = partial;
                EmitPartial(partial);
            }

            while (_recognizer.TryGetFinalText(out string nativeFinal))
            {
                EmitFinal(nativeFinal);
                _inSpeech = false;
                _silenceAccum = 0f;
            }

            if (_inSpeech && !speech && _silenceAccum >= endpointSilenceSeconds)
            {
                _inSpeech = false;
                _silenceAccum = 0f;

                string toFinalize = _lastPartial;
                if (!string.IsNullOrWhiteSpace(toFinalize))
                {
                    EmitFinal(toFinalize);
                }
                else
                {
                    _lastPartial = string.Empty;
                    EmitPartial(string.Empty);
                }

                _recognizer.ResetStream();
            }
        }

        private void EmitPartial(string text)
        {
            OnPartial?.Invoke(text);
        }

        private void EmitFinal(string text)
        {
            // When a final arrives, clear partial UI immediately.
            _lastPartial = string.Empty;
            EmitPartial(string.Empty);

            OnFinal?.Invoke(text);
        }

        public void PauseListening()
        {
            if (!_listeningEnabled) return;
            _listeningEnabled = false;

            _inSpeech = false;
            _silenceAccum = 0f;
            _lastPartial = string.Empty;
            EmitPartial(string.Empty);

            if (_recognizer != null && _recognizer.IsAvailable)
            {
                _recognizer.ResetStream();
            }

            if (microphoneStream != null && microphoneStream.IsRunning)
            {
                microphoneStream.StopMic();
                _micStarted = false;
            }

            EmitStatus("Listening paused");
        }

        public void ResumeListening()
        {
            if (_listeningEnabled) return;
            _listeningEnabled = true;

            EmitStatus("Listening resumed");

            // Attempt to start the mic immediately if everything is ready.
            // (BootstrapCoroutine will also keep trying if needed.)
            if (_hasMicPermission && !_micStarted && microphoneStream != null && _recognizer != null && _recognizer.IsAvailable)
            {
                microphoneStream.StartMic();
                _micStarted = microphoneStream.IsRunning;
                EmitStatus(_micStarted ? "Microphone started" : "Microphone failed to start");
            }
        }

        private static void LogFileIfExists(string label, string path)
        {
            try
            {
                if (!File.Exists(path))
                {
                    Debug.LogWarning($"[SpeechToTextController] Missing {label}: '{path}'");
                    return;
                }

                var fi = new FileInfo(path);
                Debug.Log($"[SpeechToTextController] {label}: {fi.Length / (1024f * 1024f):0.0} MB");
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[SpeechToTextController] {label} file check failed: {e.Message}");
            }
        }
    }
}
