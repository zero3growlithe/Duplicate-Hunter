using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using DuplicateHunter.Models;
using DuplicateHunter.Services;
using DuplicateHunter.ViewModels;
using DuplicateHunter.Views;
using Microsoft.Win32;

namespace DuplicateHunter
{
    public partial class MainWindow : Window
    {
        private readonly MainViewModel viewModel;

        public MainWindow()
        {
            InitializeComponent();
            viewModel = new MainViewModel(UserSettings.Load());
            DataContext = viewModel;
        }

        private void OnWindowLoaded(object sender, RoutedEventArgs e)
        {
            UserSettings settings = viewModel.Settings;
            if (IsUsable(settings.WindowWidth) && settings.WindowWidth >= MinWidth)
            {
                Width = settings.WindowWidth;
            }
            if (IsUsable(settings.WindowHeight) && settings.WindowHeight >= MinHeight)
            {
                Height = settings.WindowHeight;
            }
            if (settings.WindowLeft.HasValue && settings.WindowTop.HasValue
                && IsUsable(settings.WindowLeft.Value) && IsUsable(settings.WindowTop.Value))
            {
                Left = settings.WindowLeft.Value;
                Top = settings.WindowTop.Value;
                EnsureOnScreen();
            }
        }

        private static bool IsUsable(double value)
        {
            return !double.IsNaN(value) && !double.IsInfinity(value);
        }

        private void EnsureOnScreen()
        {
            double virtualLeft = SystemParameters.VirtualScreenLeft;
            double virtualTop = SystemParameters.VirtualScreenTop;
            double virtualRight = virtualLeft + SystemParameters.VirtualScreenWidth;
            double virtualBottom = virtualTop + SystemParameters.VirtualScreenHeight;

            if (Left < virtualLeft - 50 || Left > virtualRight - 100 || Top < virtualTop - 50 || Top > virtualBottom - 100)
            {
                WindowStartupLocation = WindowStartupLocation.CenterScreen;
                Left = double.NaN;
                Top = double.NaN;
            }
        }

        private void OnWindowClosing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            UserSettings settings = viewModel.Settings;
            if (WindowState == WindowState.Normal && IsUsable(Left) && IsUsable(Top) && IsUsable(Width) && IsUsable(Height))
            {
                settings.WindowLeft = Left;
                settings.WindowTop = Top;
                settings.WindowWidth = Width;
                settings.WindowHeight = Height;
            }
            settings.ScanRootsFrom(viewModel.Roots);
            settings.Save();
        }

        // ── scanning ──────────────────────────────────────────────────────────
        private async void OnScanClick(object sender, RoutedEventArgs e)
        {
            await viewModel.ScanAsync();
        }

        private void OnStopClick(object sender, RoutedEventArgs e)
        {
            viewModel.Cancel();
        }

        private void OnAddFolderClick(object sender, RoutedEventArgs e)
        {
            // the Windows folder dialog only honours a multi-selection on Windows 11, so the app brings
            // its own picker with a real extended-selection list
            string start = viewModel.Roots.Count > 0
                ? viewModel.Roots[viewModel.Roots.Count - 1]
                : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);

            FolderPickerWindow window = new FolderPickerWindow(start);
            window.Owner = this;
            if (window.ShowDialog() != true)
            {
                return;
            }

            int added = 0;
            foreach (string folder in window.SelectedFolders)
            {
                if (viewModel.AddRoot(folder))
                {
                    added++;
                }
            }
            viewModel.AnnounceFolders(added, window.SelectedFolders.Count);
        }

        private void OnRemoveFolderClick(object sender, RoutedEventArgs e)
        {
            if (RootsList.SelectedItem is string folder)
            {
                viewModel.RemoveRoot(folder);
            }
            else
            {
                MessageBox.Show(this, "Pick a folder in the list first.", "Duplicate Hunter", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }

        // ── parameters ────────────────────────────────────────────────────────
        private void OnMatchingClick(object sender, RoutedEventArgs e)
        {
            MatchOptionsWindow window = new MatchOptionsWindow(viewModel.Options);
            window.Owner = this;
            bool? accepted = window.ShowDialog();
            if (accepted != true)
            {
                return;
            }

            viewModel.Settings.Matching = window.Result;
            viewModel.Settings.Matching.Sanitize();
            viewModel.Settings.Save();
            if (viewModel.Groups.Count > 0)
            {
                MessageBox.Show(
                    this,
                    "The new matching parameters apply to the next scan.",
                    "Duplicate Hunter",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
        }

        private void OnPrioritiesClick(object sender, RoutedEventArgs e)
        {
            RankingWindow window = new RankingWindow(viewModel.Ranking);
            window.Owner = this;
            bool? accepted = window.ShowDialog();
            if (accepted != true)
            {
                return;
            }

            viewModel.Settings.Ranking = window.Result;
            viewModel.Settings.Ranking.Sanitize();
            viewModel.ReRank();
        }

        // ── acting on the ticked copies ───────────────────────────────────────
        private void OnMoveTickedClick(object sender, RoutedEventArgs e)
        {
            List<ScannedFile> files = viewModel.CheckedDuplicates();
            if (files.Count == 0)
            {
                MessageBox.Show(
                    this,
                    "Nothing is ticked. Tick the copies you want to move, or press Space on the selected rows.",
                    "Duplicate Hunter",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            MoveDuplicatesWindow window = new MoveDuplicatesWindow(viewModel.Settings, files);
            window.Owner = this;
            if (window.ShowDialog() != true)
            {
                return;
            }

            viewModel.Settings.LastMoveTargetFolder = window.TargetFolder;
            viewModel.Settings.MoveKeepFolderStructure = window.KeepFolderStructure;
            viewModel.Settings.Save();

            FileActionReport report = viewModel.MoveChecked(window.TargetFolder, window.KeepFolderStructure, window.OverwriteExisting);
            ReportOutcome(report);
        }

        private void OnDeleteTickedClick(object sender, RoutedEventArgs e)
        {
            List<ScannedFile> files = viewModel.CheckedDuplicates();
            if (files.Count == 0)
            {
                MessageBox.Show(
                    this,
                    "Nothing is ticked. Tick the copies you want to delete, or press Space on the selected rows.",
                    "Duplicate Hunter",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            MessageBoxResult first = MessageBox.Show(
                this,
                "Delete the " + files.Count + " ticked duplicate(s)? Nothing unticked is touched." + Environment.NewLine + Environment.NewLine
                + "Yes - send them to the Recycle Bin (recoverable)" + Environment.NewLine
                + "No - delete them for good" + Environment.NewLine
                + "Cancel - do nothing",
                "Delete the ticked copies",
                MessageBoxButton.YesNoCancel,
                MessageBoxImage.Warning);
            if (first == MessageBoxResult.Cancel)
            {
                return;
            }

            bool useRecycleBin = first == MessageBoxResult.Yes;
            if (!useRecycleBin)
            {
                MessageBoxResult second = MessageBox.Show(
                    this,
                    "Delete " + files.Count + " file(s) permanently? This cannot be undone.",
                    "Delete for good",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Stop,
                    MessageBoxResult.No);
                if (second != MessageBoxResult.Yes)
                {
                    return;
                }
            }

            viewModel.Settings.DeleteToRecycleBin = useRecycleBin;
            viewModel.Settings.Save();

            FileActionReport report = viewModel.DeleteChecked(useRecycleBin);
            ReportOutcome(report);
        }

        private void ReportOutcome(FileActionReport report)
        {
            if (report.FailedCount == 0)
            {
                return;
            }

            MessageBox.Show(
                this,
                report.Describe() + Environment.NewLine + Environment.NewLine + report.FailureSummary(8),
                "Duplicate Hunter",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }

        // ── ticking, removing, stepping back ─────────────────────────────────
        private void OnKeepSelectedClick(object sender, RoutedEventArgs e)
        {
            List<ScannedFile> picked = SelectedFiles();
            if (picked.Count == 0 && viewModel.CheckedDuplicates().Count == 0)
            {
                MessageBox.Show(this, "Pick a copy in the list first.", "Duplicate Hunter", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            viewModel.KeepFromSelection(picked);
        }

        private void OnRestoreRankedClick(object sender, RoutedEventArgs e)
        {
            List<DuplicateGroup> groups = SelectedGroups();
            DuplicateGroup? group = groups.Count > 0 ? groups[0] : viewModel.SelectedGroup;
            if (group == null)
            {
                MessageBox.Show(this, "Pick a group on the left first.", "Duplicate Hunter", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            viewModel.RestoreRankedTop(group);
        }

        private void OnTickAllClick(object sender, RoutedEventArgs e)
        {
            viewModel.SetEveryGroupChecked(true);
        }

        private void OnUntickAllClick(object sender, RoutedEventArgs e)
        {
            viewModel.SetEveryGroupChecked(false);
        }

        private void OnTickSelectedGroupsClick(object sender, RoutedEventArgs e)
        {
            viewModel.SetGroupsChecked(SelectedGroups(), true);
        }

        private void OnUntickSelectedGroupsClick(object sender, RoutedEventArgs e)
        {
            viewModel.SetGroupsChecked(SelectedGroups(), false);
        }

        private void OnToggleSelectedFilesClick(object sender, RoutedEventArgs e)
        {
            viewModel.ToggleChecked(SelectedFiles());
        }

        private void OnRemoveSelectedGroupsClick(object sender, RoutedEventArgs e)
        {
            viewModel.RemoveGroupsFromList(SelectedGroups());
        }

        private void OnRemoveSelectedFilesClick(object sender, RoutedEventArgs e)
        {
            viewModel.RemoveFilesFromList(SelectedFiles());
        }

        private void OnUndoClick(object sender, RoutedEventArgs e)
        {
            viewModel.Undo();
        }

        private void OnRedoClick(object sender, RoutedEventArgs e)
        {
            viewModel.Redo();
        }

        // ── keyboard ──────────────────────────────────────────────────────────
        private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
        {
            bool control = (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control;
            bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift;

            if (control && e.Key == Key.Z && !shift)
            {
                viewModel.Undo();
                e.Handled = true;
                return;
            }
            if (control && (e.Key == Key.Y || (e.Key == Key.Z && shift)))
            {
                viewModel.Redo();
                e.Handled = true;
                return;
            }

            if (viewModel.IsBusy)
            {
                return;
            }

            bool onGroups = IsFocusInside(GroupsList);
            bool onFiles = IsFocusInside(FilesList);
            if (!onGroups && !onFiles)
            {
                return;
            }

            if (e.Key == Key.Space)
            {
                // Space ticks instead of moving the selection around, and it is undoable like every other change
                if (onGroups)
                {
                    viewModel.ToggleCheckedGroups(SelectedGroups());
                }
                else
                {
                    viewModel.ToggleChecked(SelectedFiles());
                }
                e.Handled = true;
                return;
            }

            if (e.Key == Key.Delete)
            {
                // only the list is touched here; no file on the disk is deleted
                if (onGroups)
                {
                    viewModel.RemoveGroupsFromList(SelectedGroups());
                }
                else
                {
                    viewModel.RemoveFilesFromList(SelectedFiles());
                }
                e.Handled = true;
            }
        }

        private static bool IsFocusInside(DependencyObject container)
        {
            DependencyObject? current = Keyboard.FocusedElement as DependencyObject;
            while (current != null)
            {
                if (ReferenceEquals(current, container))
                {
                    return true;
                }
                current = current is Visual || current is System.Windows.Media.Media3D.Visual3D
                    ? VisualTreeHelper.GetParent(current)
                    : LogicalTreeHelper.GetParent(current);
            }
            return false;
        }

        private List<ScannedFile> SelectedFiles()
        {
            List<ScannedFile> files = new List<ScannedFile>();
            foreach (object item in FilesList.SelectedItems)
            {
                if (item is ScannedFile file)
                {
                    files.Add(file);
                }
            }
            return files;
        }

        private List<DuplicateGroup> SelectedGroups()
        {
            List<DuplicateGroup> groups = new List<DuplicateGroup>();
            foreach (object item in GroupsList.SelectedItems)
            {
                if (item is DuplicateGroup group)
                {
                    groups.Add(group);
                }
            }
            return groups;
        }

        // ── exporting ─────────────────────────────────────────────────────────
        private void OnExportKeptClick(object sender, RoutedEventArgs e)
        {
            SaveFileDialog dialog = new SaveFileDialog
            {
                Title = "Write the kept file paths",
                Filter = "Text file (*.txt)|*.txt|All files (*.*)|*.*",
                FileName = "kept-paths.txt",
                InitialDirectory = InitialExportFolder()
            };
            if (dialog.ShowDialog(this) != true)
            {
                return;
            }

            try
            {
                viewModel.ExportTopMatchPaths(dialog.FileName);
                RememberExportFolder(dialog.FileName);
            }
            catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException)
            {
                MessageBox.Show(this, "Could not write that file: " + exception.Message, "Duplicate Hunter", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void OnExportReportClick(object sender, RoutedEventArgs e)
        {
            SaveFileDialog dialog = new SaveFileDialog
            {
                Title = "Write the scan report",
                Filter = "Text file (*.txt)|*.txt|All files (*.*)|*.*",
                FileName = "duplicate-report.txt",
                InitialDirectory = InitialExportFolder()
            };
            if (dialog.ShowDialog(this) != true)
            {
                return;
            }

            try
            {
                viewModel.ExportReport(dialog.FileName);
                RememberExportFolder(dialog.FileName);
            }
            catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException)
            {
                MessageBox.Show(this, "Could not write that file: " + exception.Message, "Duplicate Hunter", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private string InitialExportFolder()
        {
            string folder = viewModel.Settings.LastExportFolder;
            return Directory.Exists(folder) ? folder : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        }

        private void RememberExportFolder(string filePath)
        {
            string? folder = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(folder))
            {
                viewModel.Settings.LastExportFolder = folder;
                viewModel.Settings.Save();
            }
        }

        // ── file helpers ──────────────────────────────────────────────────────
        private void OnFileDoubleClick(object sender, RoutedEventArgs e)
        {
            OpenSelectedFolder();
        }

        private void OnOpenFolderClick(object sender, RoutedEventArgs e)
        {
            OpenSelectedFolder();
        }

        private void OpenSelectedFolder()
        {
            ScannedFile? file = viewModel.SelectedFile;
            if (file == null)
            {
                return;
            }
            try
            {
                if (File.Exists(file.FullPath))
                {
                    Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + file.FullPath + "\"") { UseShellExecute = true });
                }
                else
                {
                    Process.Start(new ProcessStartInfo("explorer.exe", "\"" + file.Folder + "\"") { UseShellExecute = true });
                }
            }
            catch (Exception exception) when (exception is IOException || exception is InvalidOperationException || exception is System.ComponentModel.Win32Exception)
            {
                MessageBox.Show(this, "Could not open the folder: " + exception.Message, "Duplicate Hunter", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void OnCopyPathClick(object sender, RoutedEventArgs e)
        {
            ScannedFile? file = viewModel.SelectedFile;
            if (file == null)
            {
                return;
            }
            try
            {
                Clipboard.SetText(file.FullPath);
            }
            catch (COMException)
            {
                MessageBox.Show(this, "The clipboard is busy; try again in a moment.", "Duplicate Hunter", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void OnToggleThemeClick(object sender, RoutedEventArgs e)
        {
            AppTheme next = ThemeManager.Current == AppTheme.Dark ? AppTheme.Light : AppTheme.Dark;
            ThemeManager.Apply(next);
            viewModel.Settings.Theme = ThemeManager.ToSettingValue(next);
            viewModel.Settings.Save();
        }
    }
}
