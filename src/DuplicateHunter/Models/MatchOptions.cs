using System;
using System.Collections.Generic;
using System.IO;

namespace DuplicateHunter.Models
{
    /// <summary>How the scanner decides that two files are the same thing.</summary>
    public enum DuplicateMatchMode
    {
        /// <summary>Only files with the same bytes, regardless of name.</summary>
        ExactContent,

        /// <summary>Only files whose names are close enough, even when the bytes differ.</summary>
        SimilarNames,

        /// <summary>Byte-identical files first, then close names inside the leftovers.</summary>
        Both
    }

    /// <summary>Everything the "matching parameters" dialog collects, carried into one scan.</summary>
    public sealed class MatchOptions
    {
        public List<string> Roots { get; set; } = new List<string>();

        public bool IncludeSubfolders { get; set; } = true;

        /// <summary>Small files are noise: thumbnails, shortcuts and empty downloads all look alike.</summary>
        public long MinimumFileSizeBytes { get; set; } = 64 * 1024;

        public bool SkipHiddenAndSystem { get; set; } = true;

        public bool MusicOnly { get; set; }

        public DuplicateMatchMode Mode { get; set; } = DuplicateMatchMode.Both;

        /// <summary>Two names must be at least this similar before their files count as the same track.</summary>
        public double NameSimilarityPercent { get; set; } = 85.0;

        /// <summary>Length difference allowed between two copies, in seconds...</summary>
        public double DurationToleranceSeconds { get; set; } = 2.0;

        /// <summary>...or in percent of the longer track, whichever is larger.</summary>
        public double DurationTolerancePercent { get; set; } = 1.0;

        /// <summary>Compare "track.mp3" against "track.flac"; off means only the same extension can pair up.</summary>
        public bool AllowDifferentExtensions { get; set; } = true;

        /// <summary>Hash one small block per size bucket first, so big files are only read when they must be.</summary>
        public bool UseFastHashFirst { get; set; } = true;

        /// <summary>"mp3, flac" restricts the scan; empty means every file kind.</summary>
        public string ExtensionFilter { get; set; } = string.Empty;

        public double NameSimilarityFraction => Math.Max(0.0, Math.Min(1.0, NameSimilarityPercent / 100.0));

        /// <summary>The allowed length gap for a track of the given length.</summary>
        public double DurationToleranceFor(TimeSpan? duration)
        {
            if (duration == null)
            {
                return DurationToleranceSeconds;
            }
            double percentPart = duration.Value.TotalSeconds * Math.Max(0.0, DurationTolerancePercent) / 100.0;
            return Math.Max(DurationToleranceSeconds, percentPart);
        }

        /// <summary>Splits the extension filter once per scan instead of once per file.</summary>
        public HashSet<string> BuildExtensionSet()
        {
            HashSet<string> set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(ExtensionFilter))
            {
                return set;
            }

            string[] pieces = ExtensionFilter.Split(new[] { ',', ';', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string piece in pieces)
            {
                string value = piece.Trim();
                if (value.Length == 0)
                {
                    continue;
                }
                if (!value.StartsWith(".", StringComparison.Ordinal))
                {
                    value = "." + value;
                }
                set.Add(value);
            }
            return set;
        }

        public bool IsExtensionAllowed(string path, HashSet<string> allowedExtensions)
        {
            if (allowedExtensions.Count == 0)
            {
                return true;
            }
            string extension;
            try
            {
                extension = Path.GetExtension(path);
            }
            catch (ArgumentException)
            {
                return false;
            }
            return extension.Length > 0 && allowedExtensions.Contains(extension);
        }

        /// <summary>Replaces anything a JSON writer (or a tired typist) could not use with a sane value.</summary>
        public void Sanitize()
        {
            if (Roots == null)
            {
                Roots = new List<string>();
            }
            if (ExtensionFilter == null)
            {
                ExtensionFilter = string.Empty;
            }
            if (!IsFinite(NameSimilarityPercent))
            {
                NameSimilarityPercent = 85.0;
            }
            NameSimilarityPercent = Math.Max(0.0, Math.Min(100.0, NameSimilarityPercent));
            if (!IsFinite(DurationToleranceSeconds) || DurationToleranceSeconds < 0.0)
            {
                DurationToleranceSeconds = 2.0;
            }
            if (!IsFinite(DurationTolerancePercent) || DurationTolerancePercent < 0.0)
            {
                DurationTolerancePercent = 1.0;
            }
            if (MinimumFileSizeBytes < 0)
            {
                MinimumFileSizeBytes = 0;
            }
        }

        private static bool IsFinite(double value)
        {
            return !double.IsNaN(value) && !double.IsInfinity(value);
        }

        public MatchOptions Copy()
        {
            return new MatchOptions
            {
                Roots = new List<string>(Roots),
                IncludeSubfolders = IncludeSubfolders,
                MinimumFileSizeBytes = MinimumFileSizeBytes,
                SkipHiddenAndSystem = SkipHiddenAndSystem,
                MusicOnly = MusicOnly,
                Mode = Mode,
                NameSimilarityPercent = NameSimilarityPercent,
                DurationToleranceSeconds = DurationToleranceSeconds,
                DurationTolerancePercent = DurationTolerancePercent,
                AllowDifferentExtensions = AllowDifferentExtensions,
                UseFastHashFirst = UseFastHashFirst,
                ExtensionFilter = ExtensionFilter
            };
        }
    }
}
