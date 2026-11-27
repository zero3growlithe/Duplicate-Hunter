using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace DuplicateHunter.Views
{
    /// <summary>
    /// A folder browser that really does multi-select. The Windows folder dialog only honours a multi-selection
    /// on Windows 11, so picking several folders there silently returns one; this list is a plain extended-selection
    /// ListBox and behaves the same everywhere.
    /// </summary>
    public partial class FolderPickerWindow : Window
    {
        private string currentFolder = string.Empty;

        private bool loadingDrives;

        public FolderPickerWindow(string? initialFolder)
        {
            InitializeComponent();
            SelectedFolders = new List<string>();
            LoadDrives();

            string start = string.Empty;
            if (!string.IsNullOrWhiteSpace(initialFolder) && Directory.Exists(initialFolder))
            {
                start = initialFolder;
            }
            else
            {
                foreach (object item in DriveBox.Items)
                {
                    if (item is DriveEntry entry)
                    {
                        start = entry.Root;
                        break;
                    }
                }
            }

            NavigateTo(start);
            UpdateSelectionText();
        }

        /// <summary>The folders the user picked - only meaningful when the dialog returned true.</summary>
        public List<string> SelectedFolders { get; private set; }

        private void LoadDrives()
        {
            loadingDrives = true;
            try
            {
                foreach (DriveInfo drive in DriveInfo.GetDrives())
                {
                    try
                    {
                        if (!drive.IsReady || drive.DriveType == DriveType.NoRootDirectory)
                        {
                            continue;
                        }
                        string label = drive.VolumeLabel;
                        string text = label.Length > 0 ? drive.Name + "  " + label : drive.Name;
                        DriveBox.Items.Add(new DriveEntry(drive.Name, text));
                    }
                    catch (IOException)
                    {
                    }
                    catch (UnauthorizedAccessException)
                    {
                    }
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
            finally
            {
                loadingDrives = false;
            }
        }

        private void NavigateTo(string folder)
        {
            string target = folder == null ? string.Empty : folder.Trim().Trim('"');
            if (target.Length > 0)
            {
                try
                {
                    target = Path.GetFullPath(target);
                }
                catch (Exception exception) when (exception is ArgumentException || exception is NotSupportedException || exception is PathTooLongException)
                {
                    UpdateSelectionText("That path cannot be opened: " + exception.Message);
                    return;
                }
            }

            if (target.Length == 0 || !Directory.Exists(target))
            {
                UpdateSelectionText("That folder does not exist.");
                return;
            }

            currentFolder = target.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (currentFolder.Length == 0)
            {
                currentFolder = target;
            }

            PathBox.Text = currentFolder;
            SelectDriveFor(currentFolder);
            FillFolderList();
        }

        private void SelectDriveFor(string folder)
        {
            loadingDrives = true;
            try
            {
                foreach (object item in DriveBox.Items)
                {
                    if (item is DriveEntry entry && folder.StartsWith(entry.Root, StringComparison.OrdinalIgnoreCase))
                    {
                        DriveBox.SelectedItem = entry;
                        return;
                    }
                }
                DriveBox.SelectedItem = null;
            }
            finally
            {
                loadingDrives = false;
            }
        }

        private void FillFolderList()
        {
            FolderList.Items.Clear();

            List<FolderEntry> entries = new List<FolderEntry>();
            try
            {
                foreach (string child in Directory.EnumerateDirectories(currentFolder))
                {
                    try
                    {
                        FileAttributes attributes = File.GetAttributes(child);
                        if ((attributes & FileAttributes.System) != 0)
                        {
                            continue;
                        }
                        entries.Add(new FolderEntry(child));
                    }
                    catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException || exception is ArgumentException)
                    {
                    }
                }
            }
            catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException || exception is ArgumentException)
            {
                UpdateSelectionText("This folder cannot be listed: " + exception.Message);
                return;
            }

            entries.Sort((left, right) => string.Compare(left.Name, right.Name, StringComparison.CurrentCultureIgnoreCase));
            foreach (FolderEntry entry in entries)
            {
                FolderList.Items.Add(entry);
            }

            UpdateSelectionText();
        }

        private void OnUpClick(object sender, RoutedEventArgs e)
        {
            GoUp();
        }

        private void GoUp()
        {
            try
            {
                DirectoryInfo? parent = Directory.GetParent(currentFolder);
                if (parent != null)
                {
                    NavigateTo(parent.FullName);
                }
            }
            catch (Exception exception) when (exception is ArgumentException || exception is NotSupportedException || exception is IOException)
            {
                UpdateSelectionText("There is no parent folder: " + exception.Message);
            }
        }

        private void OnPathKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                NavigateTo(PathBox.Text);
                e.Handled = true;
            }
        }

        private void OnDriveChanged(object sender, SelectionChangedEventArgs e)
        {
            if (loadingDrives)
            {
                return;
            }
            if (DriveBox.SelectedItem is DriveEntry entry)
            {
                NavigateTo(entry.Root);
            }
        }

        private void OnFolderDoubleClick(object sender, MouseButtonEventArgs e)
        {
            OpenSelectedFolder();
        }

        private void OnListKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                if (OpenSelectedFolder())
                {
                    e.Handled = true;
                }
                return;
            }
            if (e.Key == Key.Back || (e.Key == Key.Up && Keyboard.Modifiers == ModifierKeys.Alt))
            {
                GoUp();
                e.Handled = true;
            }
        }

        private bool OpenSelectedFolder()
        {
            if (FolderList.SelectedItem is FolderEntry entry)
            {
                NavigateTo(entry.FullPath);
                return true;
            }
            return false;
        }

        private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            UpdateSelectionText();
        }

        private void UpdateSelectionText()
        {
            UpdateSelectionText(string.Empty);
        }

        private void UpdateSelectionText(string note)
        {
            int count = FolderList.SelectedItems.Count;
            string hint = count == 0
                ? "Ctrl-click, Shift-click or Ctrl+A to pick several folders at once."
                : count + (count == 1 ? " folder selected." : " folders selected.");
            if (note != null && note.Length > 0)
            {
                hint = note + "   " + hint;
            }
            SelectionText.Text = hint;
            AddSelectedButton.IsEnabled = count > 0;
        }

        private void OnAddSelectedClick(object sender, RoutedEventArgs e)
        {
            List<string> chosen = new List<string>();
            foreach (object item in FolderList.SelectedItems)
            {
                if (item is FolderEntry entry)
                {
                    chosen.Add(entry.FullPath);
                }
            }

            if (chosen.Count == 0)
            {
                MessageBox.Show(this, "Pick at least one folder in the list.", "Duplicate Hunter", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            SelectedFolders = chosen;
            DialogResult = true;
        }

        private void OnAddThisClick(object sender, RoutedEventArgs e)
        {
            if (currentFolder.Length == 0)
            {
                return;
            }
            SelectedFolders = new List<string> { currentFolder };
            DialogResult = true;
        }

        private void OnCancelClick(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
        }

        /// <summary>A subfolder row; ToString is what the list shows.</summary>
        private sealed class FolderEntry
        {
            public FolderEntry(string fullPath)
            {
                FullPath = fullPath;
                Name = Path.GetFileName(fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            }

            public string FullPath { get; }

            public string Name { get; }

            public override string ToString()
            {
                return Name;
            }
        }

        private sealed class DriveEntry
        {
            public DriveEntry(string root, string text)
            {
                Root = root;
                Text = text;
            }

            public string Root { get; }

            public string Text { get; }

            public override string ToString()
            {
                return Text;
            }
        }
    }
}
