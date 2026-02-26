using System;

namespace DialogFlow.SpeechToText
{
    public interface ISpeechRecognizer : IDisposable
    {
        bool IsAvailable { get; }

        void ResetStream();

        void AcceptWaveform(float[] samples16kMono);

        string GetPartialText();

        bool TryGetFinalText(out string finalText);

        bool IsEndpoint();
    }
}
