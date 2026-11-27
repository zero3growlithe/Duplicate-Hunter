using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using DuplicateHunter.Models;

namespace DuplicateHunter.Views
{
    /// <summary>
    /// The priorities dialog. The rows are built in code because each one is a checkbox, a weight slider and a
    /// live number, and there are only six of them - a data template would need a notifying wrapper for less.
    /// </summary>
    public partial class RankingWindow : Window
    {
        private readonly Dictionary<RankingCriterionKind, CheckBox> checkBoxes = new Dictionary<RankingCriterionKind, CheckBox>();

        private readonly Dictionary<RankingCriterionKind, Slider> sliders = new Dictionary<RankingCriterionKind, Slider>();

        private readonly Dictionary<RankingCriterionKind, TextBlock> weightLabels = new Dictionary<RankingCriterionKind, TextBlock>();

        private bool loading = true;

        public RankingWindow(RankingPreferences source)
        {
            InitializeComponent();
            Result = source == null ? new RankingPreferences() : source.Copy();
            BuildRows();
            ApplyToControls(Result);
            loading = false;
            UpdateAllWeightLabels();
        }

        /// <summary>The priorities to keep - only meaningful when the dialog returned true.</summary>
        public RankingPreferences Result { get; private set; }

        private void BuildRows()
        {
            foreach (RankingCriterionKind kind in RankingCriterion.AllKinds)
            {
                Grid row = new Grid { Margin = new Thickness(0, 0, 0, 8) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(250) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(60) });

                CheckBox box = new CheckBox
                {
                    Content = RankingCriterion.Describe(kind),
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(box, 0);

                Slider slider = new Slider
                {
                    Minimum = 0.0,
                    Maximum = 10.0,
                    TickFrequency = 0.5,
                    IsSnapToTickEnabled = true,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(8, 0, 8, 0)
                };
                slider.ValueChanged += OnWeightChanged;
                Grid.SetColumn(slider, 1);

                TextBlock label = new TextBlock
                {
                    VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Right
                };
                Grid.SetColumn(label, 2);

                row.Children.Add(box);
                row.Children.Add(slider);
                row.Children.Add(label);

                RowsPanel.Children.Add(row);
                checkBoxes[kind] = box;
                sliders[kind] = slider;
                weightLabels[kind] = label;
            }
        }

        private void ApplyToControls(RankingPreferences preferences)
        {
            foreach (RankingCriterionKind kind in RankingCriterion.AllKinds)
            {
                RankingCriterion? criterion = preferences.Find(kind);
                bool enabled = criterion != null && criterion.Enabled;
                double weight = criterion == null ? 1.0 : criterion.Weight;

                checkBoxes[kind].IsChecked = enabled;
                sliders[kind].Value = Math.Max(sliders[kind].Minimum, Math.Min(sliders[kind].Maximum, weight));
                sliders[kind].IsEnabled = enabled;
                weightLabels[kind].Text = WeightText(sliders[kind].Value);
            }
        }

        private void OnWeightChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (loading)
            {
                return;
            }

            foreach (KeyValuePair<RankingCriterionKind, Slider> entry in sliders)
            {
                if (ReferenceEquals(entry.Value, sender))
                {
                    weightLabels[entry.Key].Text = WeightText(e.NewValue);
                    return;
                }
            }
        }

        private void UpdateAllWeightLabels()
        {
            foreach (KeyValuePair<RankingCriterionKind, Slider> entry in sliders)
            {
                weightLabels[entry.Key].Text = WeightText(entry.Value.Value);
            }
        }

        private static string WeightText(double weight)
        {
            return weight.ToString("0.0", CultureInfo.CurrentCulture);
        }

        private void OnResetWeightsClick(object sender, RoutedEventArgs e)
        {
            RankingPreferences defaults = new RankingPreferences();
            loading = true;
            ApplyToControls(defaults);
            loading = false;
            UpdateAllWeightLabels();
        }

        private void OnOkClick(object sender, RoutedEventArgs e)
        {
            RankingPreferences updated = new RankingPreferences { Criteria = new List<RankingCriterion>() };
            foreach (RankingCriterionKind kind in RankingCriterion.AllKinds)
            {
                bool enabled = checkBoxes[kind].IsChecked == true;
                double weight = sliders[kind].Value;
                if (!enabled)
                {
                    weight = 0.0;
                }
                updated.Criteria.Add(new RankingCriterion(kind, enabled, weight));
            }

            Result = updated;
            DialogResult = true;
        }

        private void OnCancelClick(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
        }
    }
}
