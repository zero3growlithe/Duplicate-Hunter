using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using DuplicateHunter.Models;

namespace DuplicateHunter.Services
{
    /// <summary>Writes the scan out as text: either the bare list of kept paths, or a readable report.</summary>
    public static class ExportService
    {
        /// <summary>One kept file path per line, nothing else, so the list can be pasted into anything.</summary>
        public static void WriteTopMatchPaths(IEnumerable<DuplicateGroup> groups, string filePath)
        {
            StringBuilder builder = new StringBuilder();
            foreach (DuplicateGroup group in groups)
            {
                if (group.TopFile == null)
                {
                    continue;
                }
                builder.AppendLine(group.TopFile.FullPath);
            }
            File.WriteAllText(filePath, builder.ToString(), new UTF8Encoding(false));
        }

        /// <summary>The kept copy plus what was found for it, with the duplicates listed underneath.</summary>
        public static void WriteReport(IEnumerable<DuplicateGroup> groups, string filePath, int duplicateFileCount, long reclaimableBytes)
        {
            StringBuilder builder = new StringBuilder();
            builder.AppendLine("Duplicate Hunter report");
            builder.AppendLine("Created: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.CurrentCulture));
            builder.AppendLine("Groups: " + CountGroups(groups) + "   Duplicates: " + duplicateFileCount
                + "   Reclaimable: " + ValueFormat.Size(reclaimableBytes));
            builder.AppendLine();

            int groupNumber = 1;
            foreach (DuplicateGroup group in groups)
            {
                builder.AppendLine("[" + groupNumber + "] " + (group.TopFile == null ? group.Label : group.TopFile.FileName));
                builder.AppendLine("    kind      : " + group.KindText + " (" + group.SimilarityText + ")");
                builder.AppendLine("    duplicates: " + group.DuplicateCount + "   reclaimable: " + group.DuplicateBytesText);
                if (group.Note.Length > 0)
                {
                    builder.AppendLine("    note      : " + group.Note);
                }

                foreach (ScannedFile file in group.Files)
                {
                    string marker = file.IsTop ? "KEEP " : "DUPE ";
                    builder.AppendLine("    " + marker + file.SizeText + "  " + file.ModifiedText + "  " + file.FullPath);
                    if (file.IsMusic)
                    {
                        builder.AppendLine("         media: " + file.DurationText + "  " + file.BitrateText
                            + "  title: " + file.TitleText + "  artist: " + file.ArtistText
                            + "  album: " + file.AlbumText + "  track: " + file.TrackText);
                    }
                }
                if (group.TopFile != null && group.TopFile.KeepReason.Length > 0)
                {
                    builder.AppendLine("    kept because: " + group.TopFile.KeepReason);
                }
                builder.AppendLine();
                groupNumber++;
            }

            File.WriteAllText(filePath, builder.ToString(), new UTF8Encoding(false));
        }

        private static int CountGroups(IEnumerable<DuplicateGroup> groups)
        {
            int total = 0;
            foreach (DuplicateGroup group in groups)
            {
                total++;
            }
            return total;
        }
    }
}
