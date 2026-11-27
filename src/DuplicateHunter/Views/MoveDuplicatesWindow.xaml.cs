using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using DuplicateHunter.Models;
using DuplicateHunter.Services;
using Microsoft.Win32;

namespace DuplicateHunter.Views
{
    /// <summary>Asks where the duplicates should go and shows the path one of them would take.</summary>
    public partial class MoveDuplicatesWindow : Window
    {
        private readonly IReadOnlyList<ScannedFile> files;

        public MoveDuplicatesWindow(UserSettings settings, IReadOnlyList<ScannedFile> duplicates)
        {
            InitializeComponent();
            files = duplicates ?? Array.Empty<ScannedFile>();

            TargetFolder = settings == null ? string.Empty : settings.LastMoveTargetFolder;
            KeepFolderStructure = settings != null && settings.MoveKeepFolderStructure;

            CountText.Text = (files.Count == 1 ? "1 duplicate will be moved. " : files.Count + " duplicates will be moved. ")
                + "The copies that are kept stay where they are.";
            TargetFolderBox.Text = TargetFolder;
            KeepStructureCheck.IsChecked = KeepFolderStructure;
            OverwriteCheck.IsChecked = false;
            UpdatePreview();
        }

        public string TargetFolder { get; private set; }

        public bool KeepFolderStructure { get; private set; }

        public bool OverwriteExisting { get; private set; }

        private void OnBrowseClick(object sender, RoutedEventArgs e)
        {
            OpenFolderDialog dialog = new OpenFolderDialog
            {
                Title = "Where should the duplicates go?",
                Multiselect = false
            };
            if (Directory.Exists(TargetFolderBox.Text))
            {
                dialog.InitialDirectory = TargetFolderBox.Text;
            }

            if (dialog.ShowDialog(this) == true)
            {
                TargetFolderBox.Text = dialog.FolderName;
            }
        }

        private void OnTargetChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
        {
            UpdatePreview();
        }

        private void OnStructureChanged(object sender, RoutedEventArgs e)
        {
            UpdatePreview();
        }

        private void UpdatePreview()
        {
            PreviewText.Text = BuildPreview();
        }

        private string BuildPreview()
        {
            string target = TargetFolderBox.Text == null ? string.Empty : TargetFolderBox.Text.Trim();
            bool keepStructure = KeepStructureCheck.IsChecked == true;

            if (files.Count == 0)
            {
                return "Nothing to preview.";
            }

            if (target.Length == 0)
            {
                return "Pick a folder above and the first destination shows up here.";
            }

            if (!Directory.Exists(target))
            {
                return "That folder does not exist yet - it will be created:" + Environment.NewLine
                    + target + Environment.NewLine + Environment.NewLine + "Example:"
                    + Environment.NewLine + PreviewExample(target, keepStructure);
            }

            return "Example:" + Environment.NewLine + PreviewExample(target, keepStructure);
        }

        private string PreviewExample(string target, bool keepStructure)
        {
            try
            {
                string example = FileActions.BuildDestination(files[0], target, keepStructure);
                return files[0].FullPath + Environment.NewLine + "   becomes" + Environment.NewLine + example;
            }
            catch (Exception exception) when (exception is ArgumentException || exception is NotSupportedException)
            {
                return "That target cannot be used: " + exception.Message;
            }
        }

        private void OnOkClick(object sender, RoutedEventArgs e)
        {
            string target = TargetFolderBox.Text == null ? string.Empty : TargetFolderBox.Text.Trim();
            if (target.Length == 0)
            {
                MessageBox.Show(this, "Pick a folder to move the duplicates to.", "Duplicate Hunter", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            try
            {
                Path.GetFullPath(target);
            }
            catch (Exception exception) when (exception is ArgumentException || exception is NotSupportedException)
            {
                MessageBox.Show(this, "That folder path is not valid: " + exception.Message, "Duplicate Hunter", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            TargetFolder = target;
            KeepFolderStructure = KeepStructureCheck.IsChecked == true;
            OverwriteExisting = OverwriteCheck.IsChecked == true;
            DialogResult = true;
        }

        private void OnCancelClick(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
        }
    }
}
