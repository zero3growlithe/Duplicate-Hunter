using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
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

        // ── acting on the duplicates ──────────────────────────────────────────
        private void OnMoveAllClick(object sender, RoutedEventArgs e)
        {
            MoveDuplicates(null);
        }

        private void OnMoveGroupClick(object sender, RoutedEventArgs e)
        {
            MoveDuplicates(viewModel.SelectedGroup);
        }

        private void MoveDuplicates(DuplicateGroup? onlyGroup)
        {
            List<ScannedFile> files = viewModel.CollectDuplicates(onlyGroup);
            if (files.Count == 0)
            {
                MessageBox.Show(this, "There are no duplicates to move.", "Duplicate Hunter", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            MoveDuplicatesWindow window = new MoveDuplicatesWindow(viewModel.Settings, files);
            window.Owner = this;
            bool? accepted = window.ShowDialog();
            if (accepted != true)
            {
                return;
            }

            viewModel.Settings.LastMoveTargetFolder = window.TargetFolder;
            viewModel.Settings.MoveKeepFolderStructure = window.KeepFolderStructure;
            viewModel.Settings.Save();

            FileActionReport report = viewModel.MoveDuplicates(onlyGroup, window.TargetFolder, window.KeepFolderStructure, window.OverwriteExisting);
            ReportOutcome(report);
        }

        private void OnDeleteAllClick(object sender, RoutedEventArgs e)
        {
            DeleteDuplicates(null);
        }

        private void OnDeleteGroupClick(object sender, RoutedEventArgs e)
        {
            DeleteDuplicates(viewModel.SelectedGroup);
        }

        private void DeleteDuplicates(DuplicateGroup? onlyGroup)
        {
            List<ScannedFile> files = viewModel.CollectDuplicates(onlyGroup);
            if (files.Count == 0)
            {
                MessageBox.Show(this, "There are no duplicates to delete.", "Duplicate Hunter", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            string scope = onlyGroup == null ? "in every group" : "in this group";
            MessageBoxResult first = MessageBox.Show(
                this,
                "There are " + files.Count + " duplicate file(s) " + scope + "." + Environment.NewLine + Environment.NewLine
                + "Yes - send them to the Recycle Bin (recoverable)" + Environment.NewLine
                + "No - delete them for good" + Environment.NewLine
                + "Cancel - do nothing",
                "Delete duplicates",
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

            FileActionReport report = viewModel.DeleteDuplicates(onlyGroup, useRecycleBin);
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

        // ── picking the kept copy ─────────────────────────────────────────────
        private void OnKeepSelectedClick(object sender, RoutedEventArgs e)
        {
            if (viewModel.SelectedGroup == null || viewModel.SelectedFile == null)
            {
                MessageBox.Show(this, "Pick a copy in the list first.", "Duplicate Hunter", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            viewModel.KeepInstead(viewModel.SelectedGroup, viewModel.SelectedFile);
        }

        private void OnRestoreRankedClick(object sender, RoutedEventArgs e)
        {
            if (viewModel.SelectedGroup == null)
            {
                MessageBox.Show(this, "Pick a group on the left first.", "Duplicate Hunter", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            viewModel.RestoreRankedTop(viewModel.SelectedGroup);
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
