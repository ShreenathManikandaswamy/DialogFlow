using System.Collections.Generic;
using TMPro;
using UnityEngine;

namespace DialogFlow.SpeechToText
{
    public sealed class SpeechToTextTmpHud : MonoBehaviour
    {
        [SerializeField] private SpeechToTextController controller;
        [SerializeField] private TextMeshProUGUI targetText;

        [Header("Display")]
        [SerializeField] private bool showStatus = true;
        [SerializeField] private bool showPartial = true;
        [SerializeField] private bool showFinal = true;
        [SerializeField, Min(0)] private int maxFinalLines = 6;

        private string _status;
        private string _partial;
        private readonly List<string> _finalLines = new List<string>(16);

        private void Awake()
        {
            if (controller == null)
            {
                controller = GetComponent<SpeechToTextController>();
            }

            if (targetText == null)
            {
                targetText = GetComponent<TextMeshProUGUI>();
            }
        }

        private void OnEnable()
        {
            if (controller == null) return;
            controller.OnStatus += OnStatus;
            controller.OnPartial += OnPartial;
            controller.OnFinal += OnFinal;
        }

        private void OnDisable()
        {
            if (controller == null) return;
            controller.OnStatus -= OnStatus;
            controller.OnPartial -= OnPartial;
            controller.OnFinal -= OnFinal;
        }

        private void OnStatus(string message)
        {
            _status = message ?? string.Empty;
            Render();
        }

        private void OnPartial(string text)
        {
            _partial = text ?? string.Empty;
            Render();
        }

        private void OnFinal(string text)
        {
            if (!string.IsNullOrWhiteSpace(text))
            {
                _finalLines.Add(text);
                if (maxFinalLines > 0)
                {
                    while (_finalLines.Count > maxFinalLines)
                    {
                        _finalLines.RemoveAt(0);
                    }
                }
            }

            Render();
        }

        private void Render()
        {
            if (targetText == null) return;

            // Build a compact HUD without per-frame allocations.
            // This is only called when status/partial/final updates.
            string result = string.Empty;

            if (showStatus && !string.IsNullOrEmpty(_status))
            {
                result = _status;
            }

            if (showPartial)
            {
                if (result.Length > 0) result += "\n";
                result += string.IsNullOrEmpty(_partial) ? "" : _partial;
            }

            if (showFinal && _finalLines.Count > 0)
            {
                if (result.Length > 0) result += "\n";
                for (int i = 0; i < _finalLines.Count; i++)
                {
                    if (i != 0) result += "\n";
                    result += _finalLines[i];
                }
            }

            targetText.text = result;
        }
    }
}
