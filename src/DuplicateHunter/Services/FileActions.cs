using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using DuplicateHunter.Models;

namespace DuplicateHunter.Services
{
    public enum FileActionOutcome
    {
        Succeeded,
        Failed,
        Skipped
    }

    /// <summary>What happened to one duplicate.</summary>
    public sealed class FileActionItemResult
    {
        public FileActionItemResult(string sourcePath, string destinationPath, FileActionOutcome outcome, string message)
        {
            SourcePath = sourcePath ?? string.Empty;
            DestinationPath = destinationPath ?? string.Empty;
            Outcome = outcome;
            Message = message ?? string.Empty;
        }

        public string SourcePath { get; }

        public string DestinationPath { get; }

        public FileActionOutcome Outcome { get; }

        public string Message { get; }
    }

    /// <summary>The whole batch: what worked, what did not, and the one line the window shows afterwards.</summary>
    public sealed class FileActionReport
    {
        public FileActionReport(string title)
        {
            Title = title ?? string.Empty;
        }

        public string Title { get; }

        public List<FileActionItemResult> Items { get; } = new List<FileActionItemResult>();

        public int SucceededCount
        {
            get
            {
                int total = 0;
                foreach (FileActionItemResult item in Items)
                {
                    if (item.Outcome == FileActionOutcome.Succeeded)
                    {
                        total++;
                    }
                }
                return total;
            }
        }

        public int FailedCount
        {
            get
            {
                int total = 0;
                foreach (FileActionItemResult item in Items)
                {
                    if (item.Outcome == FileActionOutcome.Failed)
                    {
                        total++;
                    }
                }
                return total;
            }
        }

        public string Describe()
        {
            if (Items.Count == 0)
            {
                return "Nothing to do.";
            }
            string text = Title + ": " + SucceededCount + " done";
            if (FailedCount > 0)
            {
                text += ", " + FailedCount + " failed";
            }
            return text + ".";
        }

        /// <summary>The first few failures, so the window can explain itself without a log file.</summary>
        public string FailureSummary(int limit)
        {
            List<string> lines = new List<string>();
            foreach (FileActionItemResult item in Items)
            {
                if (item.Outcome != FileActionOutcome.Failed)
                {
                    continue;
                }
                if (lines.Count >= limit)
                {
                    break;
                }
                lines.Add(Path.GetFileName(item.SourcePath) + " - " + item.Message);
            }
            return string.Join(Environment.NewLine, lines);
        }
    }

    /// <summary>
    /// Moves and deletes the copies the user did not keep. Nothing here touches the kept file: the caller
    /// passes in <see cref="DuplicateGroup.Duplicates"/> only.
    /// </summary>
    public static class FileActions
    {
        private const uint DeleteOperation = 3;

        private const ushort AllowUndoFlag = 0x0040;

        private const ushort NoConfirmationFlag = 0x0010;

        private const ushort SilentFlag = 0x0004;

        private const ushort NoErrorUiFlag = 0x0400;

        private static readonly char[] TrimSeparators = { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar };

        /// <summary>
        /// Moves the duplicates under <paramref name="targetFolder"/>. With <paramref name="keepFolderStructure"/>
        /// the scanned folder and the folders below it are rebuilt there, so "Music\Rock\a.mp3" lands in
        /// "target\Music\Rock\a.mp3"; without it every file lands directly in the target folder.
        /// </summary>
        public static FileActionReport MoveTo(
            IEnumerable<ScannedFile> files,
            string targetFolder,
            bool keepFolderStructure,
            bool overwriteExisting)
        {
            FileActionReport report = new FileActionReport(keepFolderStructure ? "Moved with folder structure" : "Moved");
            if (string.IsNullOrWhiteSpace(targetFolder))
            {
                return report;
            }

            try
            {
                Directory.CreateDirectory(targetFolder);
            }
            catch (Exception exception) when (IsFileSystemException(exception))
            {
                report.Items.Add(new FileActionItemResult(targetFolder, targetFolder, FileActionOutcome.Failed, exception.Message));
                return report;
            }

            foreach (ScannedFile file in files)
            {
                string plannedDestination = string.Empty;
                try
                {
                    if (!File.Exists(file.FullPath))
                    {
                        report.Items.Add(new FileActionItemResult(file.FullPath, string.Empty, FileActionOutcome.Skipped, "already gone"));
                        continue;
                    }

                    plannedDestination = BuildDestination(file, targetFolder, keepFolderStructure);
                    string? folder = Path.GetDirectoryName(plannedDestination);
                    if (!string.IsNullOrEmpty(folder))
                    {
                        Directory.CreateDirectory(folder);
                    }

                    string destination = overwriteExisting ? plannedDestination : MakeUniquePath(plannedDestination);
                    if (string.Equals(destination, file.FullPath, StringComparison.OrdinalIgnoreCase))
                    {
                        report.Items.Add(new FileActionItemResult(file.FullPath, destination, FileActionOutcome.Skipped, "already in the target folder"));
                        continue;
                    }

                    File.Move(file.FullPath, destination, overwriteExisting);
                    report.Items.Add(new FileActionItemResult(file.FullPath, destination, FileActionOutcome.Succeeded, string.Empty));
                }
                catch (Exception exception) when (IsFileSystemException(exception))
                {
                    report.Items.Add(new FileActionItemResult(file.FullPath, plannedDestination, FileActionOutcome.Failed, exception.Message));
                }
            }

            return report;
        }

        /// <summary>Deletes the duplicates, through the Recycle Bin when <paramref name="useRecycleBin"/> is on.</summary>
        public static FileActionReport Delete(IEnumerable<ScannedFile> files, bool useRecycleBin)
        {
            FileActionReport report = new FileActionReport(useRecycleBin ? "Sent to the Recycle Bin" : "Deleted permanently");
            foreach (ScannedFile file in files)
            {
                try
                {
                    if (!File.Exists(file.FullPath))
                    {
                        report.Items.Add(new FileActionItemResult(file.FullPath, string.Empty, FileActionOutcome.Skipped, "already gone"));
                        continue;
                    }

                    if (useRecycleBin)
                    {
                        if (!TryRecycle(file.FullPath, out string recycleMessage))
                        {
                            report.Items.Add(new FileActionItemResult(file.FullPath, string.Empty, FileActionOutcome.Failed, recycleMessage));
                            continue;
                        }
                        report.Items.Add(new FileActionItemResult(file.FullPath, string.Empty, FileActionOutcome.Succeeded, string.Empty));
                        continue;
                    }

                    FileAttributes attributes = File.GetAttributes(file.FullPath);
                    if ((attributes & FileAttributes.ReadOnly) != 0)
                    {
                        File.SetAttributes(file.FullPath, attributes & ~FileAttributes.ReadOnly);
                    }
                    File.Delete(file.FullPath);
                    report.Items.Add(new FileActionItemResult(file.FullPath, string.Empty, FileActionOutcome.Succeeded, string.Empty));
                }
                catch (Exception exception) when (IsFileSystemException(exception))
                {
                    report.Items.Add(new FileActionItemResult(file.FullPath, string.Empty, FileActionOutcome.Failed, exception.Message));
                }
            }
            return report;
        }

        /// <summary>Where one duplicate would go; the move dialog previews this before anything is touched.</summary>
        public static string BuildDestination(ScannedFile file, string targetFolder, bool keepFolderStructure)
        {
            if (!keepFolderStructure)
            {
                return Path.Combine(targetFolder, file.FileName);
            }

            string root = (file.ScanRoot ?? string.Empty).TrimEnd(TrimSeparators);
            string rootName = Path.GetFileName(root);
            string folder = file.Folder ?? string.Empty;

            string relative = string.Empty;
            if (root.Length > 0 && folder.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            {
                relative = folder.Substring(root.Length).Trim(TrimSeparators);
            }
            else if (folder.Length > 0)
            {
                relative = folder.Trim(TrimSeparators);
                int separator = relative.LastIndexOfAny(TrimSeparators);
                relative = separator >= 0 ? relative.Substring(separator + 1) : relative;
            }

            string combined = targetFolder;
            if (rootName.Length > 0)
            {
                combined = Path.Combine(combined, rootName);
            }
            if (relative.Length > 0)
            {
                combined = Path.Combine(combined, relative);
            }
            return Path.Combine(combined, file.FileName);
        }

        /// <summary>"photo.jpg" becomes "photo (2).jpg" while a copy is already sitting there.</summary>
        public static string MakeUniquePath(string path)
        {
            if (!File.Exists(path))
            {
                return path;
            }

            string folder = Path.GetDirectoryName(path) ?? string.Empty;
            string name = Path.GetFileNameWithoutExtension(path);
            string extension = Path.GetExtension(path);
            for (int attempt = 2; attempt < 1000; attempt++)
            {
                string candidate = Path.Combine(folder, name + " (" + attempt + ")" + extension);
                if (!File.Exists(candidate))
                {
                    return candidate;
                }
            }
            return Path.Combine(folder, name + " (" + Guid.NewGuid().ToString("N").Substring(0, 8) + ")" + extension);
        }

        /// <summary>SHFileOperation with FOF_ALLOWUNDO - the Recycle Bin without dragging WinForms in.</summary>
        private static bool TryRecycle(string path, out string message)
        {
            message = string.Empty;
            try
            {
                ShellFileOperation operation = new ShellFileOperation
                {
                    Function = DeleteOperation,
                    // pFrom is a double-null-terminated list
                    From = path + "\0\0",
                    Flags = AllowUndoFlag | NoConfirmationFlag | SilentFlag | NoErrorUiFlag
                };
                int result = SHFileOperation(ref operation);
                if (result != 0)
                {
                    message = "the Recycle Bin refused it (code " + result + ")";
                    return false;
                }
                if (operation.AnyOperationsAborted)
                {
                    message = "the delete was cancelled";
                    return false;
                }
                if (!File.Exists(path))
                {
                    return true;
                }
                // a file that is still there was not recycled, so fall back to a plain delete request
                message = "the file is still there";
                return false;
            }
            catch (Exception exception) when (exception is DllNotFoundException || exception is EntryPointNotFoundException)
            {
                message = "the Recycle Bin is unavailable: " + exception.Message;
                return false;
            }
        }

        private static bool IsFileSystemException(Exception exception)
        {
            return exception is IOException
                || exception is UnauthorizedAccessException
                || exception is ArgumentException
                || exception is NotSupportedException
                || exception is System.Security.SecurityException;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct ShellFileOperation
        {
            public IntPtr WindowHandle;

            public uint Function;

            [MarshalAs(UnmanagedType.LPWStr)]
            public string From;

            [MarshalAs(UnmanagedType.LPWStr)]
            public string To;

            public ushort Flags;

            [MarshalAs(UnmanagedType.Bool)]
            public bool AnyOperationsAborted;

            public IntPtr NameMappings;

            [MarshalAs(UnmanagedType.LPWStr)]
            public string ProgressTitle;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern int SHFileOperation(ref ShellFileOperation operation);
    }
}
