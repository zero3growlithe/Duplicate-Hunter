using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using DuplicateHunter.Models;

namespace DuplicateHunter.Services
{
    /// <summary>Everything that has to survive a restart. Stored in %APPDATA%\DuplicateHunter\settings.json.</summary>
    public sealed class UserSettings
    {
        private static readonly JsonSerializerOptions SerializerOptions = new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNameCaseInsensitive = true,
            Converters = { new JsonStringEnumConverter() }
        };

        /// <summary>"Light" or "Dark"; anything else (including an older settings file) means light.</summary>
        public string Theme { get; set; } = "Light";

        /// <summary>Matching parameters, exactly as the dialog left them.</summary>
        public MatchOptions Matching { get; set; } = new MatchOptions();

        /// <summary>Which copy wins, and how strongly.</summary>
        public RankingPreferences Ranking { get; set; } = new RankingPreferences();

        public string LastMoveTargetFolder { get; set; } = string.Empty;

        public bool MoveKeepFolderStructure { get; set; }

        public bool DeleteToRecycleBin { get; set; } = true;

        public string LastExportFolder { get; set; } = string.Empty;

        public double WindowLeft { get; set; } = double.NaN;

        public double WindowTop { get; set; } = double.NaN;

        public double WindowWidth { get; set; } = 1280;

        public double WindowHeight { get; set; } = 780;

        /// <summary>Keeps the folder list and the matching parameters in step before the file is written.</summary>
        public void ScanRootsFrom(IEnumerable<string> roots)
        {
            Matching.Roots = new List<string>(roots);
        }

        public static string SettingsFilePath
        {
            get
            {
                string folder = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                return Path.Combine(folder, "DuplicateHunter", "settings.json");
            }
        }

        public static UserSettings Load()
        {
            try
            {
                string path = SettingsFilePath;
                if (!File.Exists(path))
                {
                    return new UserSettings();
                }

                string json = File.ReadAllText(path);
                if (string.IsNullOrWhiteSpace(json))
                {
                    return new UserSettings();
                }

                UserSettings? loaded = JsonSerializer.Deserialize<UserSettings>(json, SerializerOptions);
                if (loaded == null)
                {
                    return new UserSettings();
                }

                if (loaded.Matching == null)
                {
                    loaded.Matching = new MatchOptions();
                }
                if (loaded.Matching.Roots == null)
                {
                    loaded.Matching.Roots = new List<string>();
                }
                if (loaded.Ranking == null || loaded.Ranking.Criteria == null || loaded.Ranking.Criteria.Count == 0)
                {
                    loaded.Ranking = new RankingPreferences();
                }
                if (loaded.WindowWidth < 700 || double.IsNaN(loaded.WindowWidth))
                {
                    loaded.WindowWidth = 1280;
                }
                if (loaded.WindowHeight < 500 || double.IsNaN(loaded.WindowHeight))
                {
                    loaded.WindowHeight = 780;
                }
                return loaded;
            }
            catch (IOException)
            {
                return new UserSettings();
            }
            catch (UnauthorizedAccessException)
            {
                return new UserSettings();
            }
            catch (JsonException)
            {
                return new UserSettings();
            }
            catch (NotSupportedException)
            {
                return new UserSettings();
            }
        }

        public void Save()
        {
            try
            {
                string path = SettingsFilePath;
                string? folder = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(folder))
                {
                    Directory.CreateDirectory(folder);
                }
                File.WriteAllText(path, JsonSerializer.Serialize(this, SerializerOptions));
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
            catch (NotSupportedException)
            {
            }
        }
    }
}
