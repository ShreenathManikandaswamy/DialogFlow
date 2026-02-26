using UnityEngine;

namespace DialogFlow.SpeechToText
{
    public sealed class SimpleEnergyVad
    {
        private readonly float _speechThresholdRms;
        private readonly float _speechHangoverSeconds;
        private readonly int _sampleRate;

        private float _hangoverRemaining;

        public SimpleEnergyVad(int sampleRate, float speechThresholdRms = 0.02f, float speechHangoverSeconds = 0.15f)
        {
            _sampleRate = Mathf.Max(1, sampleRate);
            _speechThresholdRms = Mathf.Max(0.0001f, speechThresholdRms);
            _speechHangoverSeconds = Mathf.Max(0f, speechHangoverSeconds);
        }

        public bool IsSpeech(float[] samples)
        {
            if (samples == null || samples.Length == 0)
            {
                TickHangover(0);
                return _hangoverRemaining > 0f;
            }

            float sumSq = 0f;
            for (int i = 0; i < samples.Length; i++)
            {
                float s = samples[i];
                sumSq += s * s;
            }

            float rms = Mathf.Sqrt(sumSq / samples.Length);
            bool speechNow = rms >= _speechThresholdRms;

            if (speechNow)
            {
                _hangoverRemaining = _speechHangoverSeconds;
                return true;
            }

            TickHangover(samples.Length);
            return _hangoverRemaining > 0f;
        }

        private void TickHangover(int consumedSamples)
        {
            if (_hangoverRemaining <= 0f) return;
            float dt = consumedSamples / (float)_sampleRate;
            _hangoverRemaining = Mathf.Max(0f, _hangoverRemaining - dt);
        }
    }
}
