using System;

namespace DialogFlow.SpeechToText
{
    public sealed class NullSpeechRecognizer : ISpeechRecognizer
    {
        public bool IsAvailable => false;

        public void ResetStream() { }

        public void AcceptWaveform(float[] samples16kMono) { }

        public string GetPartialText() => string.Empty;

        public bool TryGetFinalText(out string finalText)
        {
            finalText = string.Empty;
            return false;
        }

        public bool IsEndpoint() => false;

        public void Dispose() { }
    }
}
