using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using DuplicateHunter.Models;

namespace DuplicateHunter.ViewModels
{
    /// <summary>
    /// Undo and redo for the view only: which files sit in which group, what is ticked, and which copy is kept.
    /// It deliberately does not cover moving or deleting files - those already happened on the disk, and an
    /// "undo" that cannot bring a file back would be worse than no undo at all.
    /// </summary>
    public sealed class ViewStateHistory
    {
        private const int MaxDepth = 40;

        private readonly List<ViewState> states = new List<ViewState>();

        private int position = -1;

        public event EventHandler? Changed;

        public bool CanUndo => position > 0;

        public bool CanRedo => position >= 0 && position < states.Count - 1;

        /// <summary>Forgets everything and takes the current view as the starting point.</summary>
        public void Reset(ObservableCollection<DuplicateGroup> groups)
        {
            states.Clear();
            position = -1;
            Record(groups);
        }

        /// <summary>
        /// Takes a snapshot after a change. A new change drops whatever could have been redone, the way every
        /// editor behaves.
        /// </summary>
        public void Record(ObservableCollection<DuplicateGroup> groups)
        {
            if (position >= 0 && position < states.Count - 1)
            {
                states.RemoveRange(position + 1, states.Count - position - 1);
            }

            states.Add(Capture(groups));
            if (states.Count > MaxDepth)
            {
                states.RemoveAt(0);
            }
            position = states.Count - 1;
            Changed?.Invoke(this, EventArgs.Empty);
        }

        public bool Undo(ObservableCollection<DuplicateGroup> groups)
        {
            if (!CanUndo)
            {
                return false;
            }
            position--;
            Restore(states[position], groups);
            Changed?.Invoke(this, EventArgs.Empty);
            return true;
        }

        public bool Redo(ObservableCollection<DuplicateGroup> groups)
        {
            if (!CanRedo)
            {
                return false;
            }
            position++;
            Restore(states[position], groups);
            Changed?.Invoke(this, EventArgs.Empty);
            return true;
        }

        private static ViewState Capture(ObservableCollection<DuplicateGroup> groups)
        {
            ViewState state = new ViewState();
            foreach (DuplicateGroup group in groups)
            {
                GroupState saved = new GroupState
                {
                    Group = group,
                    TopPath = group.TopFile == null ? null : group.TopFile.FullPath,
                    ManuallyPicked = group.IsManuallyPicked
                };
                foreach (ScannedFile file in group.Files)
                {
                    saved.Files.Add(new FileState { File = file, IsChecked = file.IsChecked });
                }
                state.Groups.Add(saved);
            }
            return state;
        }

        private static void Restore(ViewState state, ObservableCollection<DuplicateGroup> groups)
        {
            foreach (GroupState saved in state.Groups)
            {
                List<ScannedFile> files = new List<ScannedFile>();
                foreach (FileState file in saved.Files)
                {
                    files.Add(file.File);
                }

                saved.Group.ReplaceFiles(files);
                foreach (FileState file in saved.Files)
                {
                    file.File.IsChecked = file.IsChecked;
                }
                saved.Group.RestoreTop(
                    saved.TopPath == null ? null : saved.Group.FindByPath(saved.TopPath),
                    saved.ManuallyPicked);
            }

            groups.Clear();
            foreach (GroupState saved in state.Groups)
            {
                groups.Add(saved.Group);
            }
        }

        /// <summary>One remembered view: the groups in order, with their members and ticks.</summary>
        private sealed class ViewState
        {
            public List<GroupState> Groups { get; } = new List<GroupState>();
        }

        private sealed class GroupState
        {
            public DuplicateGroup Group { get; set; } = null!;

            public string? TopPath { get; set; }

            public bool ManuallyPicked { get; set; }

            public List<FileState> Files { get; } = new List<FileState>();
        }

        private sealed class FileState
        {
            public ScannedFile File { get; set; } = null!;

            public bool IsChecked { get; set; }
        }
    }
}
