using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;

namespace DuplicateHunter.Models
{
    public enum DuplicateGroupKind
    {
        /// <summary>The files are byte-for-byte identical.</summary>
        ExactContent,

        /// <summary>The file names are close enough to be the same track or document.</summary>
        SimilarName
    }

    /// <summary>One set of copies: the files that look like each other, and the one the ranking keeps.</summary>
    public sealed class DuplicateGroup : INotifyPropertyChanged
    {
        private ScannedFile? topFile;
        private double similarityPercent = 100.0;
        private string note = string.Empty;
        private string? manualTopPath;

        public DuplicateGroup(string label, DuplicateGroupKind kind)
        {
            Label = label ?? string.Empty;
            Kind = kind;
            Files.CollectionChanged += OnFilesChanged;
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        /// <summary>The name or hash the group was built around, as the scanner saw it.</summary>
        public string Label { get; }

        public DuplicateGroupKind Kind { get; }

        public ObservableCollection<ScannedFile> Files { get; } = new ObservableCollection<ScannedFile>();

        /// <summary>
        /// The group's own box: true when every duplicate is ticked, null when only some are. Setting it ticks or
        /// unticks every duplicate at once (the kept copy has no box).
        /// </summary>
        public bool? CheckState
        {
            get
            {
                int duplicates = 0;
                int checkedDuplicates = 0;
                foreach (ScannedFile file in Files)
                {
                    if (file.IsTop)
                    {
                        continue;
                    }
                    duplicates++;
                    if (file.IsChecked)
                    {
                        checkedDuplicates++;
                    }
                }
                if (duplicates == 0 || checkedDuplicates == 0)
                {
                    return false;
                }
                return checkedDuplicates == duplicates ? true : (bool?)null;
            }
            set
            {
                SetCheckedForDuplicates(value == true);
            }
        }

        /// <summary>
        /// Plain-bool view of <see cref="CheckState"/> for the checkbox column: a three-state box bound to a
        /// nullable bool coerces null back to false and would untick everything just by being displayed.
        /// </summary>
        public bool IsFullyChecked
        {
            get => CheckState == true;
            set => SetCheckedForDuplicates(value);
        }

        public int CheckedDuplicateCount
        {
            get
            {
                int total = 0;
                foreach (ScannedFile file in Files)
                {
                    if (!file.IsTop && file.IsChecked)
                    {
                        total++;
                    }
                }
                return total;
            }
        }

        /// <summary>Ticks or unticks every duplicate in the group; the kept copy is left alone.</summary>
        public void SetCheckedForDuplicates(bool value)
        {
            foreach (ScannedFile file in Files)
            {
                if (!file.IsTop)
                {
                    file.IsChecked = value;
                }
            }
            RaiseCheckState();
        }

        /// <summary>Swaps the whole member list, detaching and re-attaching the tick watchers on the way.</summary>
        public void ReplaceFiles(IEnumerable<ScannedFile> files)
        {
            foreach (ScannedFile existing in Files)
            {
                existing.PropertyChanged -= OnFilePropertyChanged;
            }
            Files.Clear();
            if (files != null)
            {
                foreach (ScannedFile file in files)
                {
                    Files.Add(file);
                }
            }
            RaiseCheckState();
        }

        /// <summary>Puts a remembered kept copy back, used by undo and redo.</summary>
        public void RestoreTop(ScannedFile? top, bool manuallyPicked)
        {
            foreach (ScannedFile file in Files)
            {
                file.IsTop = ReferenceEquals(file, top);
            }
            manualTopPath = manuallyPicked && top != null ? top.FullPath : null;
            TopFile = top;
            RaisePropertyChanged(nameof(IsManuallyPicked));
        }

        public ScannedFile? TopFile
        {
            get => topFile;
            private set
            {
                if (ReferenceEquals(topFile, value))
                {
                    return;
                }
                topFile = value;
                RaisePropertyChanged(nameof(TopFile));
                RaisePropertyChanged(nameof(TopNameText));
                RaisePropertyChanged(nameof(DuplicateCount));
                RaisePropertyChanged(nameof(DuplicateBytes));
                RaisePropertyChanged(nameof(DuplicateBytesText));
                RaisePropertyChanged(nameof(SummaryText));
                RaisePropertyChanged(nameof(IsManuallyPicked));
            }
        }

        /// <summary>Name similarity that started the group; 100 for byte-identical sets.</summary>
        public double SimilarityPercent
        {
            get => similarityPercent;
            set
            {
                similarityPercent = value;
                RaisePropertyChanged(nameof(SimilarityPercent));
                RaisePropertyChanged(nameof(SimilarityText));
            }
        }

        public string SimilarityText => Kind == DuplicateGroupKind.ExactContent
            ? "identical bytes"
            : SimilarityPercent.ToString("0") + "% name match";

        /// <summary>Why the files were put together, or why the pick is uncertain.</summary>
        public string Note
        {
            get => note;
            set
            {
                note = value ?? string.Empty;
                RaisePropertyChanged(nameof(Note));
            }
        }

        public string KindText => Kind == DuplicateGroupKind.ExactContent ? "identical" : "similar name";

        public int FileCount => Files.Count;

        public int DuplicateCount => topFile == null ? Files.Count : Files.Count - 1;

        public long DuplicateBytes
        {
            get
            {
                long total = 0;
                foreach (ScannedFile file in Files)
                {
                    if (!ReferenceEquals(file, topFile))
                    {
                        total += file.SizeInBytes;
                    }
                }
                return total;
            }
        }

        public string DuplicateBytesText => Services.ValueFormat.Size(DuplicateBytes);

        public string TopNameText
        {
            get
            {
                if (topFile != null)
                {
                    return topFile.FileName;
                }
                return Files.Count > 0 ? Files[0].FileName : string.Empty;
            }
        }

        public string SummaryText => FileCount
            + (FileCount == 1 ? " file · " : " files · ")
            + DuplicateCount + (DuplicateCount == 1 ? " duplicate · " : " duplicates · ")
            + DuplicateBytesText + " reclaimable";

        /// <summary>True when the user chose the kept copy instead of the ranking.</summary>
        public bool IsManuallyPicked => manualTopPath != null;

        /// <summary>The order the files were found in, best first - this is what the ranking produced.</summary>
        public IReadOnlyList<ScannedFile> Duplicates
        {
            get
            {
                List<ScannedFile> list = new List<ScannedFile>();
                foreach (ScannedFile file in Files)
                {
                    if (!ReferenceEquals(file, topFile))
                    {
                        list.Add(file);
                    }
                }
                return list;
            }
        }

        public ScannedFile? FindByPath(string path)
        {
            foreach (ScannedFile file in Files)
            {
                if (string.Equals(file.FullPath, path, StringComparison.OrdinalIgnoreCase))
                {
                    return file;
                }
            }
            return null;
        }

        /// <summary>Applies the ranking result; every other file in the group loses its "keep" mark.</summary>
        public void ApplyRanking(ScannedFile? winner)
        {
            manualTopPath = null;
            foreach (ScannedFile file in Files)
            {
                file.IsTop = ReferenceEquals(file, winner);
            }
            TopFile = winner;
        }

        /// <summary>Overrides the ranking with the copy the user clicked; the choice survives a re-sort.</summary>
        public void PickTop(ScannedFile file)
        {
            if (file == null || !Files.Contains(file))
            {
                return;
            }
            manualTopPath = file.FullPath;
            foreach (ScannedFile candidate in Files)
            {
                candidate.IsTop = ReferenceEquals(candidate, file);
            }
            TopFile = file;
            RaisePropertyChanged(nameof(IsManuallyPicked));
        }

        /// <summary>Puts the ranking back after a manual pick.</summary>
        public void ClearManualPick()
        {
            if (manualTopPath == null)
            {
                return;
            }
            manualTopPath = null;
            RaisePropertyChanged(nameof(IsManuallyPicked));
        }

        public ScannedFile? GetManuallyPickedTop()
        {
            return manualTopPath == null ? null : FindByPath(manualTopPath);
        }

        public void SortFiles()
        {
            List<ScannedFile> ordered = Files
                .OrderByDescending(file => file.IsTop)
                .ThenByDescending(file => file.Score)
                .ThenBy(file => file.FileName, StringComparer.CurrentCultureIgnoreCase)
                .ToList();

            // detach first: Clear() raises a Reset that carries no OldItems, so the tick watchers would
            // otherwise be attached twice after the first re-sort
            foreach (ScannedFile file in Files)
            {
                file.PropertyChanged -= OnFilePropertyChanged;
            }
            Files.Clear();
            foreach (ScannedFile file in ordered)
            {
                Files.Add(file);
            }
        }

        private void OnFilesChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            if (e.OldItems != null)
            {
                foreach (object item in e.OldItems)
                {
                    if (item is ScannedFile removed)
                    {
                        removed.PropertyChanged -= OnFilePropertyChanged;
                    }
                }
            }
            if (e.NewItems != null)
            {
                foreach (object item in e.NewItems)
                {
                    if (item is ScannedFile added)
                    {
                        added.PropertyChanged += OnFilePropertyChanged;
                    }
                }
            }
            RaiseCheckState();
        }

        private void OnFilePropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(ScannedFile.IsChecked) || e.PropertyName == nameof(ScannedFile.IsTop))
            {
                RaiseCheckState();
            }
        }

        private void RaiseCheckState()
        {
            RaisePropertyChanged(nameof(CheckState));
            RaisePropertyChanged(nameof(IsFullyChecked));
            RaisePropertyChanged(nameof(CheckedDuplicateCount));
        }

        private void RaisePropertyChanged(string propertyName)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }
}
