using System;
using System.Collections.Generic;
using DuplicateHunter.Models;

namespace DuplicateHunter.Services
{
    /// <summary>Everything one scan produced: the groups, the numbers the header shows and any folder it had to skip.</summary>
    public sealed class ScanResult
    {
        public List<DuplicateGroup> Groups { get; } = new List<DuplicateGroup>();

        public List<string> Warnings { get; } = new List<string>();

        public int FilesScanned { get; set; }

        public int FilesCompared { get; set; }

        public TimeSpan Elapsed { get; set; }

        public bool Cancelled { get; set; }

        /// <summary>Bytes that would come back if every duplicate went away.</summary>
        public long ReclaimableBytes
        {
            get
            {
                long total = 0;
                foreach (DuplicateGroup group in Groups)
                {
                    total += group.DuplicateBytes;
                }
                return total;
            }
        }

        public int DuplicateFileCount
        {
            get
            {
                int total = 0;
                foreach (DuplicateGroup group in Groups)
                {
                    total += group.DuplicateCount;
                }
                return total;
            }
        }

        public string SummaryText()
        {
            if (Cancelled)
            {
                return "Scan stopped · " + Groups.Count + " groups found so far";
            }
            return Groups.Count + (Groups.Count == 1 ? " group · " : " groups · ")
                + DuplicateFileCount + (DuplicateFileCount == 1 ? " duplicate · " : " duplicates · ")
                + ValueFormat.Size(ReclaimableBytes) + " reclaimable · "
                + FilesScanned + " files in " + Elapsed.TotalSeconds.ToString("0.0") + " s";
        }
    }
}
