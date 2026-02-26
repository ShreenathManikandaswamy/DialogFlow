using UnityEngine;

namespace DialogFlow.SpeechToText
{
    public sealed class SpeechToTextDebugLogger : MonoBehaviour
    {
        [SerializeField] private SpeechToTextController controller;
        [SerializeField] private bool logPartial;
        [SerializeField] private bool logFinal = true;

        private void Awake()
        {
            if (controller == null)
            {
                controller = GetComponent<SpeechToTextController>();
            }
        }

        private void OnEnable()
        {
            if (controller == null) return;
            controller.OnPartial += OnPartial;
            controller.OnFinal += OnFinal;
        }

        private void OnDisable()
        {
            if (controller == null) return;
            controller.OnPartial -= OnPartial;
            controller.OnFinal -= OnFinal;
        }

        private void OnPartial(string text)
        {
            if (!logPartial) return;
            Debug.Log($"[STT partial] {text}");
        }

        private void OnFinal(string text)
        {
            if (!logFinal) return;
            Debug.Log($"[STT final] {text}");
        }
    }
}
