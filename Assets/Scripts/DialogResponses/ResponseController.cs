using System;
using System.Collections;
using System.Collections.Generic;
using TMPro;
using UnityEngine;

namespace DialogFlow.DialogResponses
{
    public sealed class ResponseController : MonoBehaviour
    {
        [Header("Responses")]
        [Tooltip("Responses to match against the input text. Order matters for tie-breaking.")]
        [SerializeField] private List<ResponseDefinition> responses = new List<ResponseDefinition>();

        [Tooltip("Used when no response matches the input.")]
        [SerializeField] private ResponseDefinition fallbackResponse;

        [Header("Output")]
        [SerializeField] private AudioSource audioSource;
        [SerializeField] private TMP_Text subtitleText;

        [SerializeField] private bool logDecisions = true;

        [Tooltip("If the chosen response has no AudioClip, keep the subtitle visible for this many seconds.")]
        [SerializeField, Min(0f)] private float subtitleOnlySeconds = 2f;

        [Header("Phase 1 Test")]
        [SerializeField, TextArea(2, 6)] private string testInput;

        public event Action<ResponseDefinition> OnResponseStarted;
        public event Action<ResponseDefinition> OnResponseFinished;

        public string TestInput
        {
            get => testInput;
            set => testInput = value;
        }

        private Coroutine _playRoutine;
        private ResponseDefinition _current;

        private void Awake()
        {
            if (audioSource == null)
            {
                audioSource = GetComponent<AudioSource>();
            }
        }

        public void GenerateFromTestInput()
        {
            Generate(testInput);
        }

        public void Generate(string input)
        {
            ResponseDefinition chosen = ChooseResponse(input, out int score);

            if (logDecisions)
            {
                string chosenName = chosen != null ? chosen.name : "<null>";
                bool usedFallback = chosen == fallbackResponse;
                Debug.Log($"[ResponseController] Input='{input}' -> Response='{chosenName}' (score={score}, fallback={usedFallback})");
            }

            Play(chosen);
        }

        public ResponseDefinition ChooseResponse(string input)
        {
            return ChooseResponse(input, out _);
        }

        public ResponseDefinition ChooseResponse(string input, out int bestScore)
        {
            ResponseDefinition best = null;
            bestScore = int.MinValue;

            if (responses != null)
            {
                for (int i = 0; i < responses.Count; i++)
                {
                    ResponseDefinition response = responses[i];
                    if (response == null) continue;

                    if (!response.TryScoreMatch(input, out int score)) continue;

                    if (score > bestScore)
                    {
                        best = response;
                        bestScore = score;
                    }
                }
            }

            if (best != null) return best;

            // No match: use fallback. Keep the score at 0 for clarity in logs.
            bestScore = 0;
            return fallbackResponse;
        }

        public void Play(ResponseDefinition response)
        {
            StopCurrent();

            _current = response;
            if (_current == null)
            {
                Debug.LogWarning("[ResponseController] No response assigned (including fallback). Nothing to play.");
                return;
            }

            _playRoutine = StartCoroutine(PlayCoroutine(_current));
        }

        public void StopCurrent()
        {
            if (_playRoutine != null)
            {
                StopCoroutine(_playRoutine);
                _playRoutine = null;
            }

            if (audioSource != null)
            {
                audioSource.Stop();
                audioSource.clip = null;
            }

            _current = null;
        }

        private IEnumerator PlayCoroutine(ResponseDefinition response)
        {
            if (subtitleText != null)
            {
                subtitleText.text = response.Subtitle ?? string.Empty;
            }

            OnResponseStarted?.Invoke(response);

            AudioClip clip = response.AudioClip;
            if (clip != null && audioSource != null)
            {
                audioSource.clip = clip;
                audioSource.Play();

                // Wait until playback ends (or gets stopped).
                while (audioSource != null && audioSource.isPlaying)
                {
                    yield return null;
                }
            }
            else
            {
                if (subtitleOnlySeconds > 0f)
                {
                    float end = Time.realtimeSinceStartup + subtitleOnlySeconds;
                    while (Time.realtimeSinceStartup < end)
                    {
                        yield return null;
                    }
                }
            }

            OnResponseFinished?.Invoke(response);

            _playRoutine = null;
        }
    }
}
