using System;
using System.Collections.Generic;
using System.IO;

namespace DuplicateHunter.Services
{
    /// <summary>What the scanner is doing right now, pushed to the window while a scan runs.</summary>
    public sealed class ScanProgress
    {
        public string Phase { get; set; } = "Starting";

        public int FilesSeen { get; set; }

        public int FilesToCompare { get; set; }

        public int GroupsFound { get; set; }

        public string CurrentPath { get; set; } = string.Empty;

        public string Describe()
        {
            string path = CurrentPath;
            if (path.Length > 90)
            {
                path = "..." + path.Substring(path.Length - 87);
            }

            string counts = FilesToCompare > 0
                ? FilesSeen + " of " + FilesToCompare + " files"
                : FilesSeen + " files";

            string text = Phase + " · " + counts + " · " + GroupsFound
                + (GroupsFound == 1 ? " group" : " groups");
            return path.Length == 0 ? text : text + " · " + path;
        }
    }
}
