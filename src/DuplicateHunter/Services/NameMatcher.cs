using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace DuplicateHunter.Services
{
    /// <summary>
    /// Compares file names the way a person does: case, accents, track numbers, download noise in brackets
    /// and punctuation all disappear first, so "01 - Daft Punk - Get Lucky (feat. Pharrell).mp3" and
    /// "Daft Punk - Get Lucky.flac" come out as the same name.
    /// </summary>
    public static class NameMatcher
    {
        /// <summary>Two tokens this close are treated as the same word ("spirits" / "spirit").</summary>
        private const double TokenSimilarityFloor = 0.82;

        /// <summary>
        /// Names that carry different numbers are different tracks - "Track 01" is not "Track 02", and a
        /// "Part 2" is not a "Part 3" - so their similarity is capped below any sane threshold.
        /// </summary>
        private const double NumberConflictCeiling = 0.79;

        /// <summary>Name similarity when only the token sets agree; the Levenshtein half covers typos.</summary>
        private const double TokenHalfWeight = 0.5;

        private static readonly char[] Separators =
        {
            ' ', '\t', '-', '_', '.', ',', ';', ':', '!', '?', '\'', '"', '(', ')', '[', ']', '{', '}', '/', '\\', '|', '+', '&', '·', '–', '—'
        };

        private static readonly HashSet<string> NoiseWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "official", "video", "audio", "lyrics", "lyric", "hd", "hq", "mv", "m", "v", "feat", "ft", "featuring",
            "remaster", "remastered", "radio", "edit", "version", "explicit", "clean", "kbps", "kbit", "aac",
            "mp3", "flac", "copy", "kopiuj", "nowy", "nowa", "download", "www", "com", "pl"
        };

        /// <summary>The comparable form of a file name: no extension, no bracketed noise, no punctuation runs.</summary>
        public static string Normalize(string? fileNameOrPath)
        {
            if (string.IsNullOrWhiteSpace(fileNameOrPath))
            {
                return string.Empty;
            }

            string name = fileNameOrPath;
            try
            {
                string extension = Path.GetExtension(name);
                if (extension.Length > 0 && extension.Length <= 6)
                {
                    name = name.Substring(0, name.Length - extension.Length);
                }
            }
            catch (ArgumentException)
            {
                // a path with illegal characters keeps its name as-is
            }

            name = StripBracketed(name);
            name = RemoveDiacritics(name).ToLowerInvariant();
            name = StripLeadingTrackNumber(name);
            name = CollapseSeparators(name);
            return name.Trim();
        }

        /// <summary>Drops "(feat. X)", "[128kbit_AAC]", "{Official Video}" - the parts that differ between rips.</summary>
        public static string StripBracketed(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return string.Empty;
            }

            StringBuilder builder = new StringBuilder(text.Length);
            int depth = 0;
            foreach (char character in text)
            {
                if (character == '(' || character == '[' || character == '{')
                {
                    depth++;
                    continue;
                }
                if (character == ')' || character == ']' || character == '}')
                {
                    if (depth > 0)
                    {
                        depth--;
                    }
                    continue;
                }
                if (depth == 0)
                {
                    builder.Append(character);
                }
            }
            return builder.ToString();
        }

        /// <summary>"01 - Song", "01. Song", "1 Song" and "01_Song" all lose their leading number.</summary>
        public static string StripLeadingTrackNumber(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return string.Empty;
            }

            int index = 0;
            while (index < text.Length && char.IsDigit(text[index]))
            {
                index++;
            }
            if (index == 0 || index > 3)
            {
                return text;
            }

            int afterDigits = index;
            while (afterDigits < text.Length && (text[afterDigits] == ' ' || text[afterDigits] == '.' || text[afterDigits] == '-' || text[afterDigits] == '_'))
            {
                afterDigits++;
            }

            if (afterDigits >= text.Length)
            {
                // the whole name was a number, so it is not a track marker
                return text;
            }
            return text.Substring(afterDigits);
        }

        public static List<string> Tokenize(string normalizedName)
        {
            List<string> tokens = new List<string>();
            if (string.IsNullOrWhiteSpace(normalizedName))
            {
                return tokens;
            }

            foreach (string piece in normalizedName.Split(Separators, StringSplitOptions.RemoveEmptyEntries))
            {
                if (piece.Length == 0 || NoiseWords.Contains(piece))
                {
                    continue;
                }
                tokens.Add(piece);
            }
            return tokens;
        }

        /// <summary>0 (nothing alike) to 1 (same name); half token agreement, half character-level closeness.</summary>
        public static double Similarity(string? firstName, string? secondName)
        {
            string left = Normalize(firstName);
            string right = Normalize(secondName);
            return SimilarityOfNormalized(left, right);
        }

        /// <summary>Same as <see cref="Similarity"/>, for names already run through <see cref="Normalize"/>.</summary>
        public static double SimilarityOfNormalized(string left, string right)
        {
            if (left.Length == 0 || right.Length == 0)
            {
                return 0.0;
            }
            if (string.Equals(left, right, StringComparison.Ordinal))
            {
                return 1.0;
            }

            double characterScore = CharacterSimilarity(left, right);
            double tokenScore = TokenCoverage(Tokenize(left), Tokenize(right));
            double combined = TokenHalfWeight * tokenScore + (1.0 - TokenHalfWeight) * characterScore;

            // a short name fully contained in a long one is a real match ("intro" inside "intro live")
            if (left.Length >= 3 && right.Length >= 3 && (left.Contains(right, StringComparison.Ordinal) || right.Contains(left, StringComparison.Ordinal)))
            {
                combined = Math.Max(combined, 0.85);
            }

            if (!NumbersAgree(left, right))
            {
                combined = Math.Min(combined, NumberConflictCeiling);
            }
            return Math.Max(0.0, Math.Min(1.0, combined));
        }

        /// <summary>
        /// True when both names carry the same numbers in the same order; "01" and "1" count as the same number,
        /// so a padded track number does not split a group.
        /// </summary>
        public static bool NumbersAgree(string left, string right)
        {
            List<string> leftRuns = DigitRuns(left);
            List<string> rightRuns = DigitRuns(right);
            if (leftRuns.Count == 0 || rightRuns.Count == 0)
            {
                // only one side numbers itself; the ordinary similarity has to decide
                return true;
            }
            if (leftRuns.Count != rightRuns.Count)
            {
                return false;
            }
            for (int index = 0; index < leftRuns.Count; index++)
            {
                if (!string.Equals(leftRuns[index], rightRuns[index], StringComparison.Ordinal))
                {
                    return false;
                }
            }
            return true;
        }

        private static List<string> DigitRuns(string text)
        {
            List<string> runs = new List<string>();
            StringBuilder current = new StringBuilder();
            foreach (char character in text)
            {
                if (char.IsDigit(character))
                {
                    current.Append(character);
                    continue;
                }
                if (current.Length > 0)
                {
                    runs.Add(TrimZeros(current.ToString()));
                    current.Clear();
                }
            }
            if (current.Length > 0)
            {
                runs.Add(TrimZeros(current.ToString()));
            }
            return runs;
        }

        private static string TrimZeros(string digits)
        {
            string trimmed = digits.TrimStart('0');
            return trimmed.Length == 0 ? "0" : trimmed;
        }

        /// <summary>Share of the longer token list that the shorter one accounts for.</summary>
        public static double TokenCoverage(IReadOnlyList<string> left, IReadOnlyList<string> right)
        {
            if (left.Count == 0 || right.Count == 0)
            {
                return 0.0;
            }

            bool[] used = new bool[right.Count];
            int matched = 0;
            foreach (string token in left)
            {
                int bestIndex = -1;
                double bestScore = 0.0;
                for (int index = 0; index < right.Count; index++)
                {
                    if (used[index])
                    {
                        continue;
                    }
                    if (string.Equals(token, right[index], StringComparison.Ordinal))
                    {
                        bestIndex = index;
                        bestScore = 1.0;
                        break;
                    }
                    double score = CharacterSimilarity(token, right[index]);
                    if (score > bestScore)
                    {
                        bestScore = score;
                        bestIndex = index;
                    }
                }
                if (bestIndex >= 0 && bestScore >= TokenSimilarityFloor)
                {
                    used[bestIndex] = true;
                    matched++;
                }
            }

            int longer = Math.Max(left.Count, right.Count);
            return longer == 0 ? 0.0 : (double)matched / longer;
        }

        /// <summary>1 - (edit distance / longer length), the classic name comparison.</summary>
        public static double CharacterSimilarity(string left, string right)
        {
            if (left.Length == 0 && right.Length == 0)
            {
                return 1.0;
            }
            if (left.Length == 0 || right.Length == 0)
            {
                return 0.0;
            }
            if (string.Equals(left, right, StringComparison.Ordinal))
            {
                return 1.0;
            }

            int longer = Math.Max(left.Length, right.Length);
            int distance = LevenshteinDistance(left, right);
            double score = 1.0 - (double)distance / longer;
            return score < 0.0 ? 0.0 : score;
        }

        public static int LevenshteinDistance(string left, string right)
        {
            if (left.Length == 0)
            {
                return right.Length;
            }
            if (right.Length == 0)
            {
                return left.Length;
            }

            int[] previous = new int[right.Length + 1];
            int[] current = new int[right.Length + 1];
            for (int index = 0; index <= right.Length; index++)
            {
                previous[index] = index;
            }

            for (int leftIndex = 1; leftIndex <= left.Length; leftIndex++)
            {
                current[0] = leftIndex;
                for (int rightIndex = 1; rightIndex <= right.Length; rightIndex++)
                {
                    int cost = left[leftIndex - 1] == right[rightIndex - 1] ? 0 : 1;
                    int deletion = previous[rightIndex] + 1;
                    int insertion = current[rightIndex - 1] + 1;
                    int substitution = previous[rightIndex - 1] + cost;
                    current[rightIndex] = Math.Min(Math.Min(deletion, insertion), substitution);
                }
                int[] swap = previous;
                previous = current;
                current = swap;
            }

            return previous[right.Length];
        }

        private static string CollapseSeparators(string text)
        {
            StringBuilder builder = new StringBuilder(text.Length);
            bool lastWasSeparator = false;
            foreach (char character in text)
            {
                bool isSeparator = Array.IndexOf(Separators, character) >= 0 || char.IsWhiteSpace(character);
                if (isSeparator)
                {
                    if (!lastWasSeparator && builder.Length > 0)
                    {
                        builder.Append(' ');
                    }
                    lastWasSeparator = true;
                    continue;
                }
                builder.Append(character);
                lastWasSeparator = false;
            }
            return builder.ToString();
        }

        /// <summary>Folds the letters a Polish (or Nordic, or German) name loses when it is compared byte-wise.</summary>
        private static string RemoveDiacritics(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return string.Empty;
            }

            // the manual folds first, so the letters NFD cannot split are gone before the normalisation pass
            StringBuilder builder = new StringBuilder(text.Length);
            foreach (char character in text)
            {
                switch (character)
                {
                    case 'ł':
                        builder.Append('l');
                        continue;
                    case 'Ł':
                        builder.Append('L');
                        continue;
                    case 'ø':
                    case 'Ø':
                        builder.Append('o');
                        continue;
                    case 'đ':
                    case 'Đ':
                    case 'ð':
                    case 'Ð':
                        builder.Append('d');
                        continue;
                    case 'þ':
                    case 'Þ':
                        builder.Append("th");
                        continue;
                    case 'æ':
                    case 'Æ':
                        builder.Append("ae");
                        continue;
                    case 'œ':
                    case 'Œ':
                        builder.Append("oe");
                        continue;
                    case 'ß':
                        builder.Append("ss");
                        continue;
                    case 'ı':
                        builder.Append('i');
                        continue;
                }

                if (character < 128)
                {
                    builder.Append(character);
                    continue;
                }
                builder.Append(character);
            }

            string folded = StripInvalidSurrogates(builder.ToString());
            string decomposed = TryNormalize(folded, NormalizationForm.FormD);

            StringBuilder stripped = new StringBuilder(decomposed.Length);
            foreach (char part in decomposed)
            {
                if (CharUnicodeInfo.GetUnicodeCategory(part) != UnicodeCategory.NonSpacingMark)
                {
                    stripped.Append(part);
                }
            }
            return TryNormalize(stripped.ToString(), NormalizationForm.FormC);
        }

        /// <summary>
        /// NTFS allows file names with an unpaired surrogate, and <see cref="string.Normalize"/> throws
        /// "String contains invalid Unicode code points" on those - one such name would end the whole scan.
        /// Proper pairs (emoji, rare CJK) are kept; the broken halves are dropped.
        /// </summary>
        private static string StripInvalidSurrogates(string text)
        {
            bool hasLoneSurrogate = false;
            for (int index = 0; index < text.Length; index++)
            {
                char character = text[index];
                if (!char.IsSurrogate(character))
                {
                    continue;
                }
                bool paired = char.IsHighSurrogate(character)
                    && index + 1 < text.Length
                    && char.IsLowSurrogate(text[index + 1]);
                if (paired)
                {
                    index++;
                    continue;
                }
                hasLoneSurrogate = true;
                break;
            }

            if (!hasLoneSurrogate)
            {
                return text;
            }

            StringBuilder builder = new StringBuilder(text.Length);
            for (int index = 0; index < text.Length; index++)
            {
                char character = text[index];
                if (char.IsHighSurrogate(character))
                {
                    if (index + 1 < text.Length && char.IsLowSurrogate(text[index + 1]))
                    {
                        builder.Append(character);
                        builder.Append(text[index + 1]);
                        index++;
                    }
                    continue;
                }
                if (char.IsLowSurrogate(character))
                {
                    continue;
                }
                builder.Append(character);
            }
            return builder.ToString();
        }

        private static string TryNormalize(string text, NormalizationForm form)
        {
            if (text.Length == 0)
            {
                return text;
            }
            try
            {
                return text.Normalize(form);
            }
            catch (ArgumentException)
            {
                // never let one name take the scan down, even if something else slips through
                return text;
            }
        }
    }
}
