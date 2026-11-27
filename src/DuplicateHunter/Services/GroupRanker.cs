using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using DuplicateHunter.Models;

namespace DuplicateHunter.Services
{
    /// <summary>
    /// Decides which copy of a group is kept. Every enabled criterion is scaled to 0-1 inside the group and
    /// multiplied by its weight, so the winner is the best of these particular files rather than a fixed bar
    /// (a 320 kbps FLAC never loses to a 128 kbps MP3, however large the MP3 is).
    /// </summary>
    public static class GroupRanker
    {
        /// <summary>Names the criteria that made the winner win, in the words the priorities dialog uses.</summary>
        private const int ReasonLimit = 3;

        public static void RankAll(IEnumerable<DuplicateGroup> groups, RankingPreferences preferences)
        {
            foreach (DuplicateGroup group in groups)
            {
                Rank(group, preferences);
            }
        }

        public static void Rank(DuplicateGroup group, RankingPreferences preferences)
        {
            if (group == null || group.Files.Count == 0)
            {
                return;
            }

            List<ScannedFile> files = new List<ScannedFile>(group.Files);
            int count = files.Count;

            // music details are only read for files that could be music, and only once per file
            foreach (ScannedFile file in files)
            {
                if (file.IsMusic)
                {
                    file.EnsureMedia();
                }
            }

            Dictionary<RankingCriterionKind, double[]> values = new Dictionary<RankingCriterionKind, double[]>();
            foreach (RankingCriterionKind kind in RankingCriterion.AllKinds)
            {
                if (!preferences.IsActive(kind))
                {
                    continue;
                }
                double[] raw = new double[count];
                for (int index = 0; index < count; index++)
                {
                    raw[index] = RawValue(files[index], kind);
                }
                values[kind] = raw;
            }

            double[] scores = new double[count];
            double totalWeight = 0.0;
            foreach (KeyValuePair<RankingCriterionKind, double[]> entry in values)
            {
                double weight = preferences.WeightOf(entry.Key);
                if (weight <= 0.0)
                {
                    continue;
                }
                totalWeight += weight;
                double minimum = double.MaxValue;
                double maximum = double.MinValue;
                foreach (double value in entry.Value)
                {
                    if (value < minimum)
                    {
                        minimum = value;
                    }
                    if (value > maximum)
                    {
                        maximum = value;
                    }
                }
                if (maximum - minimum <= 1e-9)
                {
                    // every copy is equal here, so this criterion has nothing to say
                    continue;
                }
                for (int index = 0; index < count; index++)
                {
                    scores[index] += weight * (entry.Value[index] - minimum) / (maximum - minimum);
                }
            }

            int winnerIndex = 0;
            for (int index = 1; index < count; index++)
            {
                if (IsBetter(files[index], scores[index], files[winnerIndex], scores[winnerIndex]))
                {
                    winnerIndex = index;
                }
            }

            ScannedFile winner = files[winnerIndex];
            for (int index = 0; index < count; index++)
            {
                files[index].Score = totalWeight > 0.0 ? scores[index] / totalWeight : 0.0;
            }
            winner.KeepReason = BuildReason(files, winnerIndex, values, preferences);

            group.ApplyRanking(winner);
            group.SortFiles();
        }

        /// <summary>Higher is always better: bitrate, bytes, ticks, play time, and shallower folders come last.</summary>
        private static double RawValue(ScannedFile file, RankingCriterionKind kind)
        {
            switch (kind)
            {
                case RankingCriterionKind.HighestBitrate:
                    file.EnsureMedia();
                    return file.BitrateKbps;
                case RankingCriterionKind.LargestSize:
                    return file.SizeInBytes;
                case RankingCriterionKind.NewestModified:
                    return file.ModifiedLocal.Ticks;
                case RankingCriterionKind.NewestCreated:
                    return file.CreatedLocal.Ticks;
                case RankingCriterionKind.LongestDuration:
                    file.EnsureMedia();
                    return file.Duration == null ? 0.0 : file.Duration.Value.TotalSeconds;
                case RankingCriterionKind.ShallowestFolder:
                    return -FolderDepth(file);
                default:
                    return 0.0;
            }
        }

        /// <summary>How many folders deep the copy sits below the scanned folder; ties go to the copy nearest the top.</summary>
        private static int FolderDepth(ScannedFile file)
        {
            string folder = file.Folder;
            string root = file.ScanRoot;
            if (root.Length > 0 && folder.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            {
                string relative = folder.Substring(root.Length);
                if (relative.Length == 0)
                {
                    return 0;
                }
                int depth = 0;
                foreach (char character in relative)
                {
                    if (character == Path.DirectorySeparatorChar || character == Path.AltDirectorySeparatorChar)
                    {
                        depth++;
                    }
                }
                return Math.Max(1, depth);
            }

            int fallback = 0;
            foreach (char character in folder)
            {
                if (character == Path.DirectorySeparatorChar || character == Path.AltDirectorySeparatorChar)
                {
                    fallback++;
                }
            }
            return fallback;
        }

        /// <summary>Score first, then the two habits the user named: the larger file, then the fresher modification.</summary>
        private static bool IsBetter(ScannedFile candidate, double candidateScore, ScannedFile current, double currentScore)
        {
            if (candidateScore > currentScore + 1e-6)
            {
                return true;
            }
            if (candidateScore < currentScore - 1e-6)
            {
                return false;
            }
            if (candidate.SizeInBytes != current.SizeInBytes)
            {
                return candidate.SizeInBytes > current.SizeInBytes;
            }
            if (candidate.ModifiedLocal.Ticks != current.ModifiedLocal.Ticks)
            {
                return candidate.ModifiedLocal.Ticks > current.ModifiedLocal.Ticks;
            }
            return string.Compare(candidate.FullPath, current.FullPath, StringComparison.OrdinalIgnoreCase) < 0;
        }

        private static string BuildReason(
            List<ScannedFile> files,
            int winnerIndex,
            Dictionary<RankingCriterionKind, double[]> values,
            RankingPreferences preferences)
        {
            List<string> reasons = new List<string>();
            foreach (KeyValuePair<RankingCriterionKind, double[]> entry in values)
            {
                double[] raw = entry.Value;
                double maximum = double.MinValue;
                double minimum = double.MaxValue;
                foreach (double value in raw)
                {
                    if (value > maximum)
                    {
                        maximum = value;
                    }
                    if (value < minimum)
                    {
                        minimum = value;
                    }
                }
                if (maximum - minimum <= 1e-9)
                {
                    continue;
                }
                if (Math.Abs(raw[winnerIndex] - maximum) > 1e-9)
                {
                    continue;
                }
                switch (entry.Key)
                {
                    case RankingCriterionKind.HighestBitrate:
                        reasons.Add("best bitrate (" + ValueFormat.Bitrate(files[winnerIndex].BitrateKbps) + ")");
                        break;
                    case RankingCriterionKind.LargestSize:
                        reasons.Add("largest copy (" + files[winnerIndex].SizeText + ")");
                        break;
                    case RankingCriterionKind.NewestModified:
                        reasons.Add("newest modification (" + files[winnerIndex].ModifiedText + ")");
                        break;
                    case RankingCriterionKind.NewestCreated:
                        reasons.Add("newest creation (" + files[winnerIndex].CreatedText + ")");
                        break;
                    case RankingCriterionKind.LongestDuration:
                        reasons.Add("longest play time (" + files[winnerIndex].DurationText + ")");
                        break;
                    case RankingCriterionKind.ShallowestFolder:
                        reasons.Add("nearest the scanned folder");
                        break;
                }
            }

            if (reasons.Count == 0)
            {
                return "highest overall score";
            }

            StringBuilder builder = new StringBuilder();
            for (int index = 0; index < reasons.Count && index < ReasonLimit; index++)
            {
                if (index > 0)
                {
                    builder.Append(", ");
                }
                builder.Append(reasons[index]);
            }
            return builder.ToString();
        }
    }
}
