using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DuplicateHunter.Models;
using DuplicateHunter.Services;

namespace DuplicateHunter.ViewModels
{
    /// <summary>State of the window: the folders, the scan, the groups on the left and the copies on the right.</summary>
    public sealed class MainViewModel : INotifyPropertyChanged
    {
        private readonly DuplicateFinder finder = new DuplicateFinder();
        private CancellationTokenSource? cancellation;
        private DuplicateGroup? selectedGroup;
        private ScannedFile? selectedFile;
        private bool isBusy;
        private string statusText = "Add the folders to look in, then press Scan.";
        private string progressText = string.Empty;

        public MainViewModel(UserSettings settings)
        {
            Settings = settings ?? new UserSettings();
            foreach (string root in Settings.Matching.Roots)
            {
                if (root.Length > 0 && !Roots.Contains(root, StringComparer.OrdinalIgnoreCase))
                {
                    Roots.Add(root);
                }
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        public UserSettings Settings { get; }

        public MatchOptions Options => Settings.Matching;

        public RankingPreferences Ranking => Settings.Ranking;

        public ObservableCollection<string> Roots { get; } = new ObservableCollection<string>();

        public ObservableCollection<DuplicateGroup> Groups { get; } = new ObservableCollection<DuplicateGroup>();

        /// <summary>Every copy inside the selected group, the kept one first.</summary>
        public ObservableCollection<ScannedFile> SelectedFiles { get; } = new ObservableCollection<ScannedFile>();

        public DuplicateGroup? SelectedGroup
        {
            get => selectedGroup;
            set
            {
                if (ReferenceEquals(selectedGroup, value))
                {
                    return;
                }
                selectedGroup = value;
                RaisePropertyChanged(nameof(SelectedGroup));
                RaisePropertyChanged(nameof(GroupHeaderText));
                RaisePropertyChanged(nameof(HasSelectedGroup));
                RefreshSelectedFiles();
            }
        }

        public ScannedFile? SelectedFile
        {
            get => selectedFile;
            set
            {
                if (ReferenceEquals(selectedFile, value))
                {
                    return;
                }
                selectedFile = value;
                RaisePropertyChanged(nameof(SelectedFile));
                RaisePropertyChanged(nameof(DetailsText));
                RaisePropertyChanged(nameof(HasSelectedFile));
            }
        }

        public bool IsBusy
        {
            get => isBusy;
            private set
            {
                if (isBusy == value)
                {
                    return;
                }
                isBusy = value;
                RaisePropertyChanged(nameof(IsBusy));
                RaisePropertyChanged(nameof(IsIdle));
                RaisePropertyChanged(nameof(HasResults));
            }
        }

        public bool IsIdle => !isBusy;

        public bool HasResults => !isBusy && Groups.Count > 0;

        public bool HasSelectedGroup => selectedGroup != null;

        public bool HasSelectedFile => selectedFile != null;

        public string StatusText
        {
            get => statusText;
            private set
            {
                statusText = value ?? string.Empty;
                RaisePropertyChanged(nameof(StatusText));
            }
        }

        public string ProgressText
        {
            get => progressText;
            private set
            {
                progressText = value ?? string.Empty;
                RaisePropertyChanged(nameof(ProgressText));
            }
        }

        public string GroupHeaderText
        {
            get
            {
                if (selectedGroup == null)
                {
                    return "Click a group on the left to see its copies.";
                }
                string kept = selectedGroup.TopFile == null ? "nothing" : selectedGroup.TopFile.FileName;
                return selectedGroup.SummaryText + " · keeping: " + kept;
            }
        }

        /// <summary>The metadata panel under the copies list.</summary>
        public string DetailsText
        {
            get
            {
                if (selectedFile == null)
                {
                    return "Click a copy to see its size, dates and - for music - bitrate, length and tags.";
                }

                ScannedFile file = selectedFile;
                List<string> lines = new List<string>
                {
                    file.FullPath,
                    "size: " + file.SizeText + "   modified: " + file.ModifiedText + "   created: " + file.CreatedText,
                    "role: " + (file.IsTop ? "kept copy" : "duplicate") + "   score: " + file.ScoreText
                };
                if (file.KeepReason.Length > 0)
                {
                    lines.Add("why: " + file.KeepReason);
                }
                if (file.IsMusic)
                {
                    lines.Add("length: " + file.DurationText + "   bitrate: " + file.BitrateText
                        + "   average: " + file.AverageBitrateText + "   container: " + file.ContainerText);
                    lines.Add("title: " + file.TitleText + "   artist: " + file.ArtistText);
                    lines.Add("album: " + file.AlbumText + "   track: " + file.TrackText
                        + (file.HasTags ? string.Empty : "   (no tags read)"));
                }
                return string.Join(Environment.NewLine, lines);
            }
        }

        // ── folders ───────────────────────────────────────────────────────────
        public bool AddRoot(string folder)
        {
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
            {
                StatusText = "That folder does not exist.";
                return false;
            }

            string trimmed = folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (trimmed.Length == 0)
            {
                trimmed = folder;
            }
            if (Roots.Contains(trimmed, StringComparer.OrdinalIgnoreCase))
            {
                StatusText = "That folder is already in the list.";
                return false;
            }

            Roots.Add(trimmed);
            Settings.Matching.Roots = new List<string>(Roots);
            Settings.Save();
            StatusText = "Added " + trimmed + ".";
            return true;
        }

        /// <summary>One summary line after the picker, instead of the last folder's message winning.</summary>
        public void AnnounceFolders(int added, int chosen)
        {
            if (chosen <= 0)
            {
                return;
            }
            if (added == 0)
            {
                StatusText = chosen == 1
                    ? "That folder was already in the list."
                    : "All " + chosen + " folders were already in the list.";
                return;
            }
            StatusText = added == chosen
                ? (added == 1 ? "Added 1 folder." : "Added " + added + " folders.")
                : "Added " + added + " of " + chosen + " folders; the rest were already listed.";
        }

        public void RemoveRoot(string folder)
        {
            if (folder == null)
            {
                return;
            }
            if (Roots.Remove(folder))
            {
                Settings.Matching.Roots = new List<string>(Roots);
                Settings.Save();
                StatusText = "Removed " + folder + ".";
            }
        }

        // ── scan ──────────────────────────────────────────────────────────────
        public async Task ScanAsync()
        {
            if (IsBusy)
            {
                return;
            }
            if (Roots.Count == 0)
            {
                StatusText = "Add at least one folder to look in.";
                return;
            }

            Options.Roots = new List<string>(Roots);
            Settings.Save();

            Groups.Clear();
            SelectedGroup = null;
            SelectedFile = null;
            IsBusy = true;
            ProgressText = "Starting...";
            StatusText = "Scanning...";

            cancellation = new CancellationTokenSource();
            Progress<ScanProgress> progress = new Progress<ScanProgress>(snapshot => ProgressText = snapshot.Describe());

            try
            {
                ScanResult result = await finder.FindAsync(Options, Ranking, progress, cancellation.Token);
                foreach (DuplicateGroup group in result.Groups)
                {
                    Groups.Add(group);
                }

                SelectedGroup = Groups.Count > 0 ? Groups[0] : null;
                StatusText = result.SummaryText();
                if (result.Warnings.Count > 0)
                {
                    StatusText += " · " + result.Warnings.Count + (result.Warnings.Count == 1 ? " folder skipped" : " folders skipped");
                }
                RaisePropertyChanged(nameof(HasResults));
            }
            catch (OperationCanceledException)
            {
                StatusText = "Scan stopped.";
            }
            catch (Exception exception)
            {
                // a scan walks whatever happens to be on the disk, so a surprise is reported in the status
                // line rather than taking the window down (odd file names, a vanished drive, a full disk)
                StatusText = "Scan failed: " + exception.Message;
            }
            finally
            {
                IsBusy = false;
                ProgressText = string.Empty;
                cancellation?.Dispose();
                cancellation = null;
                RaisePropertyChanged(nameof(HasResults));
            }
        }

        public void Cancel()
        {
            CancellationTokenSource? source = cancellation;
            if (source != null && !source.IsCancellationRequested)
            {
                source.Cancel();
                StatusText = "Stopping...";
            }
        }

        // ── ranking ───────────────────────────────────────────────────────────
        /// <summary>Re-decides the kept copy in every group without re-reading a single file.</summary>
        public void ReRank()
        {
            if (Groups.Count == 0)
            {
                return;
            }
            GroupRanker.RankAll(Groups, Ranking);
            RefreshSelectedFiles();
            RaisePropertyChanged(nameof(GroupHeaderText));
            StatusText = "Kept copies re-ranked with the current priorities.";
            Settings.Save();
        }

        /// <summary>Overrides the ranking inside one group; the pick sticks to that group only.</summary>
        public void KeepInstead(DuplicateGroup group, ScannedFile file)
        {
            if (group == null || file == null || !group.Files.Contains(file))
            {
                return;
            }

            group.PickTop(file);
            foreach (ScannedFile candidate in group.Files)
            {
                candidate.KeepReason = string.Empty;
            }
            file.KeepReason = "picked by you";
            group.SortFiles();
            RefreshSelectedFiles();
            RaisePropertyChanged(nameof(GroupHeaderText));
            StatusText = "'" + file.FileName + "' is now the copy to keep in that group.";
        }

        /// <summary>Drops the manual pick and hands the decision back to the priorities.</summary>
        public void RestoreRankedTop(DuplicateGroup group)
        {
            if (group == null)
            {
                return;
            }
            group.ClearManualPick();
            GroupRanker.Rank(group, Ranking);
            RefreshSelectedFiles();
            RaisePropertyChanged(nameof(GroupHeaderText));
            StatusText = "That group keeps the copy the priorities chose again.";
        }

        // ── acting on duplicates ──────────────────────────────────────────────
        public List<ScannedFile> CollectDuplicates(DuplicateGroup? onlyGroup)
        {
            List<ScannedFile> files = new List<ScannedFile>();
            if (onlyGroup != null)
            {
                foreach (ScannedFile file in onlyGroup.Duplicates)
                {
                    files.Add(file);
                }
                return files;
            }

            foreach (DuplicateGroup group in Groups)
            {
                foreach (ScannedFile file in group.Duplicates)
                {
                    files.Add(file);
                }
            }
            return files;
        }

        public FileActionReport MoveDuplicates(DuplicateGroup? onlyGroup, string targetFolder, bool keepFolderStructure, bool overwriteExisting)
        {
            List<ScannedFile> files = CollectDuplicates(onlyGroup);
            if (files.Count == 0)
            {
                StatusText = "There are no duplicates to move.";
                return new FileActionReport("Move");
            }

            FileActionReport report = FileActions.MoveTo(files, targetFolder, keepFolderStructure, overwriteExisting);
            ApplyReport(report, onlyGroup);
            return report;
        }

        public FileActionReport DeleteDuplicates(DuplicateGroup? onlyGroup, bool useRecycleBin)
        {
            List<ScannedFile> files = CollectDuplicates(onlyGroup);
            if (files.Count == 0)
            {
                StatusText = "There are no duplicates to delete.";
                return new FileActionReport("Delete");
            }

            FileActionReport report = FileActions.Delete(files, useRecycleBin);
            ApplyReport(report, onlyGroup);
            return report;
        }

        /// <summary>Takes the files that really left the disk out of the groups, and drops groups that shrank to one.</summary>
        private void ApplyReport(FileActionReport report, DuplicateGroup? onlyGroup)
        {
            HashSet<string> removedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (FileActionItemResult item in report.Items)
            {
                if (item.Outcome == FileActionOutcome.Succeeded
                    || (item.Outcome == FileActionOutcome.Skipped && item.Message == "already gone"))
                {
                    removedPaths.Add(item.SourcePath);
                }
            }

            if (removedPaths.Count > 0)
            {
                List<DuplicateGroup> toRemove = new List<DuplicateGroup>();
                foreach (DuplicateGroup group in Groups)
                {
                    if (onlyGroup != null && !ReferenceEquals(group, onlyGroup))
                    {
                        continue;
                    }

                    List<ScannedFile> gone = new List<ScannedFile>();
                    foreach (ScannedFile file in group.Files)
                    {
                        if (removedPaths.Contains(file.FullPath))
                        {
                            gone.Add(file);
                        }
                    }
                    foreach (ScannedFile file in gone)
                    {
                        group.Files.Remove(file);
                    }
                    if (group.Files.Count < 2)
                    {
                        toRemove.Add(group);
                    }
                }

                foreach (DuplicateGroup group in toRemove)
                {
                    if (ReferenceEquals(group, selectedGroup))
                    {
                        SelectedGroup = null;
                    }
                    Groups.Remove(group);
                }
                RaisePropertyChanged(nameof(HasResults));
            }

            StatusText = report.Describe();
            if (report.FailedCount > 0)
            {
                StatusText += " " + report.FailureSummary(3).Replace(Environment.NewLine, "; ");
            }
            RaisePropertyChanged(nameof(GroupHeaderText));
        }

        // ── exporting ─────────────────────────────────────────────────────────
        public void ExportTopMatchPaths(string filePath)
        {
            ExportService.WriteTopMatchPaths(Groups, filePath);
            StatusText = "Wrote " + Groups.Count + (Groups.Count == 1 ? " kept path to " : " kept paths to ") + filePath + ".";
        }

        public void ExportReport(string filePath)
        {
            int duplicates = 0;
            long bytes = 0;
            foreach (DuplicateGroup group in Groups)
            {
                duplicates += group.DuplicateCount;
                bytes += group.DuplicateBytes;
            }
            ExportService.WriteReport(Groups, filePath, duplicates, bytes);
            StatusText = "Wrote the report to " + filePath + ".";
        }

        public void RefreshSelectedFiles()
        {
            SelectedFiles.Clear();
            if (selectedGroup == null)
            {
                SelectedFile = null;
                return;
            }

            foreach (ScannedFile file in selectedGroup.Files)
            {
                SelectedFiles.Add(file);
            }
            SelectedFile = SelectedFiles.Count > 0 ? SelectedFiles[0] : null;
        }

        private void RaisePropertyChanged(string propertyName)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }
}
