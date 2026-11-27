using System;
using System.Collections.Generic;

namespace DuplicateHunter.Models
{
    /// <summary>One thing that can make a copy the one worth keeping.</summary>
    public enum RankingCriterionKind
    {
        HighestBitrate,
        LargestSize,
        NewestModified,
        NewestCreated,
        LongestDuration,
        ShallowestFolder
    }

    public sealed class RankingCriterion
    {
        public RankingCriterion()
        {
        }

        public RankingCriterion(RankingCriterionKind kind, bool enabled, double weight)
        {
            Kind = kind;
            Enabled = enabled;
            Weight = weight;
        }

        public RankingCriterionKind Kind { get; set; }

        public bool Enabled { get; set; }

        /// <summary>How much this criterion matters next to the others; 0 disables it as surely as the checkbox.</summary>
        public double Weight { get; set; } = 1.0;

        public string Description => Describe(Kind);

        public static string Describe(RankingCriterionKind kind)
        {
            switch (kind)
            {
                case RankingCriterionKind.HighestBitrate:
                    return "Highest bitrate";
                case RankingCriterionKind.LargestSize:
                    return "Largest file size";
                case RankingCriterionKind.NewestModified:
                    return "Newest modification date";
                case RankingCriterionKind.NewestCreated:
                    return "Newest creation date";
                case RankingCriterionKind.LongestDuration:
                    return "Longest play time";
                case RankingCriterionKind.ShallowestFolder:
                    return "Closest to the scanned folder";
                default:
                    return kind.ToString();
            }
        }

        public static IReadOnlyList<RankingCriterionKind> AllKinds { get; } = new[]
        {
            RankingCriterionKind.HighestBitrate,
            RankingCriterionKind.LargestSize,
            RankingCriterionKind.NewestModified,
            RankingCriterionKind.NewestCreated,
            RankingCriterionKind.LongestDuration,
            RankingCriterionKind.ShallowestFolder
        };
    }

    /// <summary>
    /// The ranking the groups are ordered by. Every enabled criterion pushes the copies apart inside its own
    /// group, so the winner is always "the best of these files" and never a global threshold.
    /// </summary>
    public sealed class RankingPreferences
    {
        /// <summary>Bitrate and size lead for music, dates decide the rest - which is what the user asked for.</summary>
        public static List<RankingCriterion> CreateDefault()
        {
            return new List<RankingCriterion>
            {
                new RankingCriterion(RankingCriterionKind.HighestBitrate, true, 6.0),
                new RankingCriterion(RankingCriterionKind.LargestSize, true, 5.0),
                new RankingCriterion(RankingCriterionKind.NewestModified, true, 3.0),
                new RankingCriterion(RankingCriterionKind.NewestCreated, true, 2.0),
                new RankingCriterion(RankingCriterionKind.LongestDuration, true, 2.0),
                new RankingCriterion(RankingCriterionKind.ShallowestFolder, true, 1.0)
            };
        }

        public List<RankingCriterion> Criteria { get; set; } = CreateDefault();

        public RankingCriterion? Find(RankingCriterionKind kind)
        {
            foreach (RankingCriterion criterion in Criteria)
            {
                if (criterion.Kind == kind)
                {
                    return criterion;
                }
            }
            return null;
        }

        /// <summary>True when the criterion is switched on and its weight is above zero.</summary>
        public bool IsActive(RankingCriterionKind kind)
        {
            RankingCriterion? criterion = Find(kind);
            return criterion != null && criterion.Enabled && criterion.Weight > 0.0;
        }

        public double WeightOf(RankingCriterionKind kind)
        {
            RankingCriterion? criterion = Find(kind);
            return criterion == null ? 0.0 : Math.Max(0.0, criterion.Weight);
        }

        /// <summary>Drops weights that would break the JSON writer or the ranking maths.</summary>
        public void Sanitize()
        {
            if (Criteria == null || Criteria.Count == 0)
            {
                Criteria = CreateDefault();
                return;
            }

            foreach (RankingCriterion criterion in Criteria)
            {
                if (double.IsNaN(criterion.Weight) || double.IsInfinity(criterion.Weight) || criterion.Weight < 0.0)
                {
                    criterion.Weight = 0.0;
                }
                criterion.Weight = Math.Min(10.0, criterion.Weight);
            }
        }

        /// <summary>Resets every weight to the shipped values but keeps the enabled flags.</summary>
        public void ResetWeights()
        {
            foreach (RankingCriterion shipped in CreateDefault())
            {
                RankingCriterion? existing = Find(shipped.Kind);
                if (existing != null)
                {
                    existing.Weight = shipped.Weight;
                }
            }
        }

        public RankingPreferences Copy()
        {
            RankingPreferences copy = new RankingPreferences { Criteria = new List<RankingCriterion>() };
            foreach (RankingCriterion criterion in Criteria)
            {
                copy.Criteria.Add(new RankingCriterion(criterion.Kind, criterion.Enabled, criterion.Weight));
            }
            return copy;
        }
    }
}
