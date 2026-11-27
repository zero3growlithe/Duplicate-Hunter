using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using DuplicateHunter.Models;

namespace DuplicateHunter.Views
{
    /// <summary>The "matching parameters" dialog; it edits a copy and hands it back only when OK is pressed.</summary>
    public partial class MatchOptionsWindow : Window
    {
        private readonly MatchOptions working;

        private bool loading = true;

        public MatchOptionsWindow(MatchOptions source)
        {
            InitializeComponent();
            working = source == null ? new MatchOptions() : source.Copy();
            Result = working;
            LoadIntoControls(working);
            loading = false;
            SimilaritySlider.ValueChanged += OnSimilarityChanged;
            UpdateSimilarityLabel();
        }

        /// <summary>The parameters to keep - only meaningful when the dialog returned true.</summary>
        public MatchOptions Result { get; private set; }

        private void LoadIntoControls(MatchOptions options)
        {
            ModeBox.SelectedIndex = options.Mode == DuplicateMatchMode.ExactContent
                ? 1
                : options.Mode == DuplicateMatchMode.SimilarNames ? 2 : 0;

            MinimumSizeBox.Text = (options.MinimumFileSizeBytes / 1024L).ToString(CultureInfo.CurrentCulture);
            SimilaritySlider.Value = Math.Max(SimilaritySlider.Minimum, Math.Min(SimilaritySlider.Maximum, options.NameSimilarityPercent));
            DurationSecondsBox.Text = options.DurationToleranceSeconds.ToString("0.#", CultureInfo.CurrentCulture);
            DurationPercentBox.Text = options.DurationTolerancePercent.ToString("0.#", CultureInfo.CurrentCulture);
            ExtensionFilterBox.Text = options.ExtensionFilter;
            SubfoldersCheck.IsChecked = options.IncludeSubfolders;
            SkipHiddenCheck.IsChecked = options.SkipHiddenAndSystem;
            MusicOnlyCheck.IsChecked = options.MusicOnly;
            DifferentExtensionsCheck.IsChecked = options.AllowDifferentExtensions;
            FastHashCheck.IsChecked = options.UseFastHashFirst;
        }

        private void OnDefaultsClick(object sender, RoutedEventArgs e)
        {
            MatchOptions defaults = new MatchOptions();
            // the roots belong to the window, not to this dialog
            defaults.Roots = working.Roots;
            LoadIntoControls(defaults);
            UpdateSimilarityLabel();
        }

        private void OnSimilarityChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (loading)
            {
                return;
            }
            UpdateSimilarityLabel();
        }

        private void UpdateSimilarityLabel()
        {
            SimilarityLabel.Text = "Names must be at least " + SimilaritySlider.Value.ToString("0", CultureInfo.CurrentCulture) + " % alike";
        }

        private void OnOkClick(object sender, RoutedEventArgs e)
        {
            MatchOptions updated = working.Copy();

            updated.Mode = ModeBox.SelectedIndex == 1
                ? DuplicateMatchMode.ExactContent
                : ModeBox.SelectedIndex == 2 ? DuplicateMatchMode.SimilarNames : DuplicateMatchMode.Both;

            long kilobytes = ParseLong(MinimumSizeBox.Text, 64);
            if (kilobytes < 0)
            {
                kilobytes = 0;
            }
            updated.MinimumFileSizeBytes = kilobytes * 1024L;

            updated.NameSimilarityPercent = SimilaritySlider.Value;
            updated.DurationToleranceSeconds = ParseDouble(DurationSecondsBox.Text, updated.DurationToleranceSeconds);
            updated.DurationTolerancePercent = ParseDouble(DurationPercentBox.Text, updated.DurationTolerancePercent);
            updated.ExtensionFilter = ExtensionFilterBox.Text == null ? string.Empty : ExtensionFilterBox.Text.Trim();
            updated.IncludeSubfolders = SubfoldersCheck.IsChecked == true;
            updated.SkipHiddenAndSystem = SkipHiddenCheck.IsChecked == true;
            updated.MusicOnly = MusicOnlyCheck.IsChecked == true;
            updated.AllowDifferentExtensions = DifferentExtensionsCheck.IsChecked == true;
            updated.UseFastHashFirst = FastHashCheck.IsChecked == true;

            if (updated.DurationToleranceSeconds < 0.0)
            {
                updated.DurationToleranceSeconds = 0.0;
            }
            if (updated.DurationTolerancePercent < 0.0)
            {
                updated.DurationTolerancePercent = 0.0;
            }

            Result = updated;
            DialogResult = true;
        }

        private void OnCancelClick(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
        }

        private static long ParseLong(string? text, long fallback)
        {
            if (long.TryParse(text, NumberStyles.Integer, CultureInfo.CurrentCulture, out long value))
            {
                return value;
            }
            return fallback;
        }

        private static double ParseDouble(string? text, double fallback)
        {
            if (double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out double value))
            {
                return value;
            }
            if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value))
            {
                return value;
            }
            return fallback;
        }
    }
}
