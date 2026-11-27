using System;

namespace DuplicateHunter.Models
{
    /// <summary>What a music or video file says about itself: length, bitrate and the usual tags.</summary>
    public sealed class MediaInfo
    {
        public TimeSpan? Duration { get; set; }

        /// <summary>Bitrate straight from the stream header (CBR frame, Xing average, FLAC stream info). 0 when unknown.</summary>
        public int HeaderBitrateKbps { get; set; }

        /// <summary>File size over duration - always available once the length is known, which is what VBR files need.</summary>
        public double AverageBitrateKbps { get; set; }

        public string Title { get; set; } = string.Empty;

        public string Artist { get; set; } = string.Empty;

        public string Album { get; set; } = string.Empty;

        public string TrackNumber { get; set; } = string.Empty;

        /// <summary>True when at least one tag was read; the lists otherwise fall back to the file name.</summary>
        public bool HasTags { get; set; }

        /// <summary>The bitrate the ranking uses: the header value when there is one, the average otherwise.</summary>
        public double EffectiveBitrateKbps => HeaderBitrateKbps > 0 ? HeaderBitrateKbps : AverageBitrateKbps;

        public string ContainerName { get; set; } = string.Empty;
    }
}
