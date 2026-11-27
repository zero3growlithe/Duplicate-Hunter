using System;
using System.Collections.Generic;
using System.IO;

namespace DuplicateHunter.Services
{
    /// <summary>Which file kinds the scanner can look at, by extension.</summary>
    public static class FileKinds
    {
        private static readonly HashSet<string> MusicExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".mp3", ".flac", ".wav", ".m4a", ".aac", ".ogg", ".opus", ".wma", ".aiff", ".aif", ".ape", ".alac"
        };

        private static readonly HashSet<string> ImageExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".tif", ".tiff", ".webp", ".heic", ".psd"
        };

        private static readonly HashSet<string> VideoExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".mp4", ".mkv", ".avi", ".mov", ".wmv", ".webm", ".m4v", ".mpg", ".mpeg", ".ts"
        };

        private static readonly HashSet<string> ArchiveExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".zip", ".rar", ".7z", ".tar", ".gz", ".bz2"
        };

        public static bool IsMusicFile(string? path)
        {
            return HasExtension(MusicExtensions, path);
        }

        public static bool IsImageFile(string? path)
        {
            return HasExtension(ImageExtensions, path);
        }

        public static bool IsVideoFile(string? path)
        {
            return HasExtension(VideoExtensions, path);
        }

        public static bool IsArchiveFile(string? path)
        {
            return HasExtension(ArchiveExtensions, path);
        }

        /// <summary>Everything the metadata reader understands; other kinds still match, they just carry no media details.</summary>
        public static bool HasReadableMedia(string? path)
        {
            return IsMusicFile(path) || IsVideoFile(path);
        }

        private static bool HasExtension(HashSet<string> extensions, string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return false;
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
            return extension.Length > 0 && extensions.Contains(extension);
        }
    }
}
