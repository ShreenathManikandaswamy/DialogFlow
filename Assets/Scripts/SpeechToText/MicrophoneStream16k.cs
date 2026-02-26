using System;
using UnityEngine;

namespace DialogFlow.SpeechToText
{
    public sealed class MicrophoneStream16k : MonoBehaviour
    {
        public const int TargetSampleRate = 16000;

        [SerializeField] private bool autoStart = true;
        [SerializeField] private string deviceName = null;
        [SerializeField] private int clipLengthSeconds = 1;

        public bool IsRunning => _clip != null;
        public int ActualSampleRate => _clip != null ? _clip.frequency : 0;

        private AudioClip _clip;
        private string _deviceInUse;
        private int _lastPosition;

        private float[] _readBuffer;

        public event Action<float[]> OnSamples16k;

        private void Start()
        {
            // On Android, don't auto-start the microphone from Start(), because it can trigger
            // a permission prompt while other startup work is running (model install, native init),
            // which can lead to Unity pause timeouts / ANR-like behavior.
            // The SpeechToTextController will request permission first and start the mic explicitly.
#if UNITY_ANDROID && !UNITY_EDITOR
            if (autoStart)
            {
                Debug.Log("[MicrophoneStream16k] autoStart ignored on Android. Start mic from controller after permission is granted.");
            }
#else
            if (autoStart)
            {
                StartMic();
            }
#endif
        }

        private void OnDisable()
        {
            StopMic();
        }

        public void StartMic()
        {
            if (_clip != null) return;

#if UNITY_ANDROID && !UNITY_EDITOR
            if (!UnityEngine.Android.Permission.HasUserAuthorizedPermission(UnityEngine.Android.Permission.Microphone))
            {
                Debug.LogWarning("[MicrophoneStream16k] Microphone permission not granted yet. Not starting mic.");
                return;
            }
#endif

            string requestedDevice = string.IsNullOrWhiteSpace(deviceName) ? null : deviceName;

            // On some platforms (macOS in particular), passing "" or requesting an unsupported
            // frequency can cause Microphone.Start() to fail with "invalid parameter".
            string[] devices = Microphone.devices;
            if (devices == null || devices.Length == 0)
            {
                Debug.LogError("[MicrophoneStream16k] No microphone devices found.");
                return;
            }

            // Use the requested device if it's present; otherwise fall back to the first device.
            if (requestedDevice != null)
            {
                bool found = false;
                for (int i = 0; i < devices.Length; i++)
                {
                    if (string.Equals(devices[i], requestedDevice, StringComparison.Ordinal))
                    {
                        found = true;
                        break;
                    }
                }

                if (!found)
                {
                    Debug.LogWarning($"[MicrophoneStream16k] Requested mic '{requestedDevice}' not found. Falling back to '{devices[0]}'.");
                    requestedDevice = null;
                }
            }

            _deviceInUse = requestedDevice ?? devices[0];

            // Choose a capture frequency that the device supports; we'll always resample to 16 kHz.
            int captureFrequency = AudioSettings.outputSampleRate;
            Microphone.GetDeviceCaps(_deviceInUse, out int minFreq, out int maxFreq);
            if (minFreq == 0 && maxFreq == 0)
            {
                // Unknown caps: prefer a common, widely-supported rate.
                captureFrequency = (captureFrequency > 0) ? captureFrequency : 48000;
            }
            else
            {
                // Prefer TargetSampleRate if supported; otherwise clamp to the supported range.
                captureFrequency = TargetSampleRate;
                if (captureFrequency < minFreq) captureFrequency = minFreq;
                else if (captureFrequency > maxFreq) captureFrequency = maxFreq;
            }

            int lengthSec = Mathf.Clamp(clipLengthSeconds, 1, 10);

            Debug.Log($"[MicrophoneStream16k] Starting mic '{_deviceInUse}' captureRate={captureFrequency}Hz (target={TargetSampleRate}Hz)");
            _clip = Microphone.Start(_deviceInUse, true, lengthSec, captureFrequency);
            _lastPosition = 0;
            _readBuffer = new float[Mathf.Max(1, captureFrequency / 10)];
        }

        public void StopMic()
        {
            if (_clip == null) return;
            Microphone.End(_deviceInUse);
            _clip = null;
            _deviceInUse = null;
            _lastPosition = 0;
        }

        private void Update()
        {
            if (_clip == null) return;

            int pos = Microphone.GetPosition(_deviceInUse);
            if (pos < 0) return;

            int sampleRate = _clip.frequency;
            int clipSamples = _clip.samples;
            if (clipSamples <= 0) return;

            int samplesAvailable = pos >= _lastPosition ? (pos - _lastPosition) : (clipSamples - _lastPosition + pos);
            if (samplesAvailable <= 0) return;

            if (_readBuffer == null || _readBuffer.Length < samplesAvailable)
            {
                _readBuffer = new float[Mathf.NextPowerOfTwo(samplesAvailable)];
            }

            int read = 0;
            if (pos >= _lastPosition)
            {
                _clip.GetData(_readBuffer, _lastPosition);
                read = samplesAvailable;
            }
            else
            {
                int tail = clipSamples - _lastPosition;
                _clip.GetData(_readBuffer, _lastPosition);
                if (_readBuffer.Length < tail + pos)
                {
                    Array.Resize(ref _readBuffer, Mathf.NextPowerOfTwo(tail + pos));
                }

                if (pos > 0)
                {
                    var headBuf = new float[pos];
                    _clip.GetData(headBuf, 0);
                    Array.Copy(headBuf, 0, _readBuffer, tail, pos);
                }

                read = tail + pos;
            }

            _lastPosition = pos;

            if (read <= 0) return;

            if (sampleRate == TargetSampleRate)
            {
                float[] chunk = new float[read];
                Array.Copy(_readBuffer, 0, chunk, 0, read);
                OnSamples16k?.Invoke(chunk);
                return;
            }

            float[] resampled = ResampleLinear(_readBuffer, read, sampleRate, TargetSampleRate);
            if (resampled.Length > 0)
            {
                OnSamples16k?.Invoke(resampled);
            }
        }

        private static float[] ResampleLinear(float[] input, int inputCount, int srcRate, int dstRate)
        {
            if (inputCount <= 0 || srcRate <= 0 || dstRate <= 0) return Array.Empty<float>();

            double ratio = (double)dstRate / srcRate;
            int outputCount = Mathf.Max(1, (int)Math.Floor(inputCount * ratio));

            float[] output = new float[outputCount];
            double step = (double)srcRate / dstRate;

            for (int i = 0; i < outputCount; i++)
            {
                double srcIndex = i * step;
                int i0 = (int)Math.Floor(srcIndex);
                int i1 = Mathf.Min(i0 + 1, inputCount - 1);
                double frac = srcIndex - i0;

                float s0 = input[i0];
                float s1 = input[i1];
                output[i] = (float)((1.0 - frac) * s0 + frac * s1);
            }

            return output;
        }
    }
}
