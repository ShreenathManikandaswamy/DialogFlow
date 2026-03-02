using System.Collections;
using DialogFlow.DialogResponses;
using DialogFlow.SpeechToText;
using UnityEngine;

namespace DialogFlow.CompleteFlow
{
    public sealed class CompleteFlowController : MonoBehaviour
    {
        [Header("Inputs")]
        [SerializeField] private SpeechToTextController speechToText;

        [Header("Responses")]
        [SerializeField] private ResponseController responseController;

        [Header("Flow")]
        [Tooltip("Pause STT while a response is playing.")]
        [SerializeField] private bool pauseListeningDuringResponse = true;

        [Tooltip("Wait before resuming listening after a response finishes.")]
        [SerializeField, Min(0f)] private float resumeDelaySeconds = 0.5f;

        private bool _busy;
        private Coroutine _resumeRoutine;

        private void Awake()
        {
            if (speechToText == null)
            {
                speechToText = FindObjectOfType<SpeechToTextController>();
            }

            if (responseController == null)
            {
                responseController = FindObjectOfType<ResponseController>();
            }
        }

        private void OnEnable()
        {
            if (speechToText != null)
            {
                speechToText.OnFinal += OnFinal;
            }

            if (responseController != null)
            {
                responseController.OnResponseFinished += OnResponseFinished;
            }
        }

        private void OnDisable()
        {
            if (speechToText != null)
            {
                speechToText.OnFinal -= OnFinal;
            }

            if (responseController != null)
            {
                responseController.OnResponseFinished -= OnResponseFinished;
            }

            if (_resumeRoutine != null)
            {
                StopCoroutine(_resumeRoutine);
                _resumeRoutine = null;
            }

            _busy = false;
        }

        private void OnFinal(string text)
        {
            if (_busy) return;
            if (string.IsNullOrWhiteSpace(text)) return;
            if (responseController == null) return;

            _busy = true;

            if (pauseListeningDuringResponse && speechToText != null)
            {
                speechToText.PauseListening();
            }

            responseController.Generate(text);
        }

        private void OnResponseFinished(ResponseDefinition response)
        {
            if (!_busy) return;

            if (_resumeRoutine != null)
            {
                StopCoroutine(_resumeRoutine);
                _resumeRoutine = null;
            }

            _resumeRoutine = StartCoroutine(ResumeCoroutine());
        }

        private IEnumerator ResumeCoroutine()
        {
            if (resumeDelaySeconds > 0f)
            {
                yield return new WaitForSecondsRealtime(resumeDelaySeconds);
            }

            if (pauseListeningDuringResponse && speechToText != null)
            {
                speechToText.ResumeListening();
            }

            _busy = false;
            _resumeRoutine = null;
        }
    }
}
