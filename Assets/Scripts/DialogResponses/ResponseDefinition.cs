using System;
using System.Collections.Generic;
using UnityEngine;

namespace DialogFlow.DialogResponses
{
    [CreateAssetMenu(menuName = "DialogFlow/Response Definition", fileName = "ResponseDefinition")]
    public sealed class ResponseDefinition : ScriptableObject
    {
        [Header("Match")]
        [Tooltip("Keywords (single words or phrases) to look for in the input text.")]
        [SerializeField] private List<string> keywords = new List<string>();

        [Tooltip("If true, ALL keywords must be present to match. If false, ANY keyword match is enough.")]
        [SerializeField] private bool requireAllKeywords;

        [Header("Response")]
        [SerializeField] private AudioClip audioClip;

        [TextArea(2, 6)]
        [SerializeField] private string subtitle;

        public IReadOnlyList<string> Keywords => keywords;
        public bool RequireAllKeywords => requireAllKeywords;
        public AudioClip AudioClip => audioClip;
        public string Subtitle => subtitle;

        public bool TryScoreMatch(string input, out int score)
        {
            score = 0;
            if (string.IsNullOrWhiteSpace(input)) return false;
            if (keywords == null || keywords.Count == 0) return false;

            string normalizedInput = TextMatch.Normalize(input);
            if (string.IsNullOrEmpty(normalizedInput)) return false;

            HashSet<string> inputWords = TextMatch.ExtractWords(normalizedInput);

            int matched = 0;
            int requiredCount = 0;

            for (int i = 0; i < keywords.Count; i++)
            {
                string rawKeyword = keywords[i];
                if (string.IsNullOrWhiteSpace(rawKeyword)) continue;

                requiredCount++;
                string normalizedKeyword = TextMatch.Normalize(rawKeyword);
                if (string.IsNullOrEmpty(normalizedKeyword)) continue;

                bool isPhrase = TextMatch.ContainsWhitespace(normalizedKeyword);
                bool found = isPhrase
                    ? normalizedInput.IndexOf(normalizedKeyword, StringComparison.Ordinal) >= 0
                    : inputWords.Contains(normalizedKeyword);

                if (found) matched++;
            }

            if (requiredCount == 0) return false;
            if (requireAllKeywords && matched < requiredCount) return false;
            if (!requireAllKeywords && matched == 0) return false;

            score = matched;
            return true;
        }

        private static class TextMatch
        {
            public static string Normalize(string text)
            {
                if (string.IsNullOrWhiteSpace(text)) return string.Empty;
                return text.Trim().ToLowerInvariant();
            }

            public static bool ContainsWhitespace(string text)
            {
                for (int i = 0; i < text.Length; i++)
                {
                    if (char.IsWhiteSpace(text[i])) return true;
                }
                return false;
            }

            public static HashSet<string> ExtractWords(string normalizedInput)
            {
                var words = new HashSet<string>(StringComparer.Ordinal);

                // Tokenize into words of letters/digits, to avoid substring traps like "hi" in "this".
                int start = -1;
                for (int i = 0; i < normalizedInput.Length; i++)
                {
                    char c = normalizedInput[i];
                    bool isWordChar = char.IsLetterOrDigit(c);

                    if (isWordChar)
                    {
                        if (start < 0) start = i;
                    }
                    else
                    {
                        if (start >= 0)
                        {
                            words.Add(normalizedInput.Substring(start, i - start));
                            start = -1;
                        }
                    }
                }

                if (start >= 0)
                {
                    words.Add(normalizedInput.Substring(start, normalizedInput.Length - start));
                }

                return words;
            }
        }
    }
}
