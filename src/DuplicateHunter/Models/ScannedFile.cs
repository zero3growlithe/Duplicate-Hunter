using System;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using DuplicateHunter.Services;

namespace DuplicateHunter.Models
{
    /// <summary>
    /// One file a scan found: what the size and date columns need straight away, and the media details on
    /// demand (they cost a file open each, so nothing is read until a row is shown or the ranking needs it).
    /// </summary>
    public sealed class ScannedFile : INotifyPropertyChanged
    {
        private MediaInfo? media;
        private bool mediaLoaded;
        private bool isTop;
        private bool isChecked = true;
        private double score;
        private string keepReason = string.Empty;

        public ScannedFile(string fullPath, string scanRoot, long sizeInBytes, DateTime createdLocal, DateTime modifiedLocal)
        {
            FullPath = fullPath ?? string.Empty;
            ScanRoot = scanRoot ?? string.Empty;
            SizeInBytes = sizeInBytes;
            CreatedLocal = createdLocal;
            ModifiedLocal = modifiedLocal;
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        public string FullPath { get; }

        /// <summary>The folder this file was found under; used to keep its place when duplicates are moved.</summary>
        public string ScanRoot { get; }

        public long SizeInBytes { get; }

        public DateTime CreatedLocal { get; }

        public DateTime ModifiedLocal { get; }

        public string FileName
        {
            get
            {
                string name = Path.GetFileName(FullPath);
                return name.Length == 0 ? FullPath : name;
            }
        }

        public string Folder
        {
            get
            {
                try
                {
                    return Path.GetDirectoryName(FullPath) ?? string.Empty;
                }
                catch (ArgumentException)
                {
                    return string.Empty;
                }
            }
        }

        public string Extension
        {
            get
            {
                try
                {
                    return Path.GetExtension(FullPath).ToLowerInvariant();
                }
                catch (ArgumentException)
                {
                    return string.Empty;
                }
            }
        }

        public bool IsMusic => FileKinds.IsMusicFile(FullPath);

        public string SizeText => ValueFormat.Size(SizeInBytes);

        public string ModifiedText => ValueFormat.Date(ModifiedLocal);

        public string CreatedText => ValueFormat.Date(CreatedLocal);

        public MediaInfo? Media
        {
            get
            {
                EnsureMedia();
                return media;
            }
        }

        public bool MediaLoaded => mediaLoaded;

        /// <summary>Reads the container header once; a file the reader does not understand keeps null media.</summary>
        public void EnsureMedia()
        {
            if (mediaLoaded)
            {
                return;
            }
            mediaLoaded = true;
            media = MediaMetadataReader.Read(FullPath, SizeInBytes);
            RaisePropertyChanged(nameof(DurationText));
            RaisePropertyChanged(nameof(BitrateText));
            RaisePropertyChanged(nameof(AverageBitrateText));
            RaisePropertyChanged(nameof(TitleText));
            RaisePropertyChanged(nameof(ArtistText));
            RaisePropertyChanged(nameof(AlbumText));
            RaisePropertyChanged(nameof(TrackText));
            RaisePropertyChanged(nameof(ContainerText));
            RaisePropertyChanged(nameof(HasTags));
        }

        public string DurationText => media == null ? ValueFormat.Unknown : ValueFormat.Duration(media.Duration);

        public string BitrateText => media == null || media.EffectiveBitrateKbps <= 0.5
            ? ValueFormat.Unknown
            : ValueFormat.Bitrate(media.EffectiveBitrateKbps);

        public string AverageBitrateText => media == null || media.AverageBitrateKbps <= 0.5
            ? ValueFormat.Unknown
            : ValueFormat.Bitrate(media.AverageBitrateKbps);

        public string TitleText
        {
            get
            {
                if (media != null && media.Title.Length > 0)
                {
                    return media.Title;
                }
                string name = Path.GetFileNameWithoutExtension(FullPath);
                return name.Length == 0 ? FileName : name;
            }
        }

        public string ArtistText => media != null && media.Artist.Length > 0 ? media.Artist : ValueFormat.Unknown;

        public string AlbumText => media != null && media.Album.Length > 0 ? media.Album : ValueFormat.Unknown;

        public string TrackText => media != null && media.TrackNumber.Length > 0 ? media.TrackNumber : ValueFormat.Unknown;

        public string ContainerText => media != null && media.ContainerName.Length > 0 ? media.ContainerName : ValueFormat.Unknown;

        public bool HasTags => media != null && media.HasTags;

        public TimeSpan? Duration => media?.Duration;

        public double BitrateKbps => media == null ? 0.0 : media.EffectiveBitrateKbps;

        /// <summary>True for the copy that is kept; the group list is built from this.</summary>
        public bool IsTop
        {
            get => isTop;
            set
            {
                if (isTop == value)
                {
                    return;
                }
                isTop = value;
                if (isTop)
                {
                    // the copy that is kept is never a candidate for the actions
                    isChecked = false;
                    RaisePropertyChanged(nameof(IsChecked));
                }
                RaisePropertyChanged(nameof(IsTop));
                RaisePropertyChanged(nameof(RoleText));
                RaisePropertyChanged(nameof(IsCheckable));
            }
        }

        /// <summary>
        /// Ticked means "the move, delete and keep buttons are allowed to touch this file". Only the duplicates
        /// carry the tick; the kept copy's box is disabled.
        /// </summary>
        public bool IsChecked
        {
            get => isChecked;
            set
            {
                if (isChecked == value)
                {
                    return;
                }
                isChecked = value;
                RaisePropertyChanged(nameof(IsChecked));
            }
        }

        public bool IsCheckable => !isTop;

        /// <summary>How strongly this file wins the ranking inside its group.</summary>
        public double Score
        {
            get => score;
            set
            {
                score = value;
                RaisePropertyChanged(nameof(Score));
                RaisePropertyChanged(nameof(ScoreText));
            }
        }

        public string ScoreText => score.ToString("0.0", CultureInfo.CurrentCulture);

        /// <summary>Which criteria decided the pick, in the words the priorities dialog uses.</summary>
        public string KeepReason
        {
            get => keepReason;
            set
            {
                keepReason = value ?? string.Empty;
                RaisePropertyChanged(nameof(KeepReason));
            }
        }

        public string RoleText => isTop ? "keep" : "duplicate";

        public void RaiseMetadataChanged()
        {
            mediaLoaded = false;
            media = null;
            EnsureMedia();
        }

        private void RaisePropertyChanged(string propertyName)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }
}
