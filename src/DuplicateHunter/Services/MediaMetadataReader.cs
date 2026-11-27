using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using DuplicateHunter.Models;

namespace DuplicateHunter.Services
{
    /// <summary>
    /// Reads length, bitrate and tags out of container headers only - nothing is ever decoded and nothing is
    /// read in full: an MP3 needs its first megabyte, an OGG its last 64 KB, an MP4 a window at each end.
    /// Every parser was diffed against ffprobe before it was written here (see the notes in the README).
    /// </summary>
    public static class MediaMetadataReader
    {
        private const int Mpeg1SamplesPerFrame = 1152;

        private const int Mpeg2SamplesPerFrame = 576;

        private const int HeaderWindowBytes = 1024 * 1024;

        private const int TailWindowBytes = 64 * 1024;

        private const int Mp4WindowBytes = 4 * 1024 * 1024;

        /// <summary>MPEG1 Layer III bitrates for indices 0-14, in kbps.</summary>
        private static readonly int[] Mpeg1Layer3Bitrates = { 0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320 };

        /// <summary>MPEG2 / MPEG2.5 Layer III bitrates for indices 0-14, in kbps.</summary>
        private static readonly int[] Mpeg2Layer3Bitrates = { 0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160 };

        private static readonly int[] Mpeg1SampleRates = { 44100, 48000, 32000 };

        private static readonly int[] Mpeg2SampleRates = { 22050, 24000, 16000 };

        private static readonly int[] Mpeg25SampleRates = { 11025, 12000, 8000 };

        private static readonly object CacheLock = new object();

        private static readonly Dictionary<string, MediaInfo?> Cache = new Dictionary<string, MediaInfo?>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Length, bitrate and tags for one file; null when the container is not understood.</summary>
        public static MediaInfo? Read(string path, long sizeInBytes)
        {
            if (string.IsNullOrWhiteSpace(path) || sizeInBytes <= 0)
            {
                return null;
            }

            lock (CacheLock)
            {
                if (Cache.TryGetValue(path, out MediaInfo? cached))
                {
                    return cached;
                }
            }

            MediaInfo? info = null;
            try
            {
                string extension = Path.GetExtension(path).ToLowerInvariant();
                switch (extension)
                {
                    case ".mp3":
                        info = ReadMp3(path, sizeInBytes);
                        break;
                    case ".flac":
                        info = ReadFlac(path, sizeInBytes);
                        break;
                    case ".wav":
                    case ".aif":
                    case ".aiff":
                        info = ReadWav(path, sizeInBytes);
                        break;
                    case ".ogg":
                    case ".opus":
                        info = ReadOgg(path, sizeInBytes);
                        break;
                    case ".m4a":
                    case ".mp4":
                    case ".m4v":
                    case ".mov":
                        info = ReadMp4(path, sizeInBytes);
                        break;
                    default:
                        info = null;
                        break;
                }
            }
            catch (IOException)
            {
                info = null;
            }
            catch (UnauthorizedAccessException)
            {
                info = null;
            }
            catch (ArgumentException)
            {
                info = null;
            }
            catch (NotSupportedException)
            {
                info = null;
            }

            if (info != null)
            {
                Gate(info, sizeInBytes);
            }

            lock (CacheLock)
            {
                Cache[path] = info;
            }
            return info;
        }

        /// <summary>Forgets one file, so a size or tag change is picked up on the next read.</summary>
        public static void Forget(string path)
        {
            lock (CacheLock)
            {
                Cache.Remove(path);
            }
        }

        /// <summary>Drops values that cannot be true (0, negative, NaN, over 24 h) and fills in the average bitrate.</summary>
        private static void Gate(MediaInfo info, long sizeInBytes)
        {
            if (info.Duration != null)
            {
                double seconds = info.Duration.Value.TotalSeconds;
                if (double.IsNaN(seconds) || double.IsInfinity(seconds) || seconds <= 0.0 || seconds > 24.0 * 3600.0)
                {
                    info.Duration = null;
                }
            }

            if (info.Duration != null)
            {
                double seconds = info.Duration.Value.TotalSeconds;
                info.AverageBitrateKbps = sizeInBytes * 8.0 / seconds / 1000.0;
            }
        }

        // ── MP3 ───────────────────────────────────────────────────────────────
        private static MediaInfo? ReadMp3(string path, long sizeInBytes)
        {
            byte[] buffer = ReadWindow(path, 0, HeaderWindowBytes);
            if (buffer.Length < 4)
            {
                return null;
            }

            MediaInfo info = new MediaInfo { ContainerName = "MP3" };
            int audioStart = 0;
            if (buffer.Length > 10 && buffer[0] == (byte)'I' && buffer[1] == (byte)'D' && buffer[2] == (byte)'3')
            {
                int tagSize = (buffer[6] & 0x7F) << 21 | (buffer[7] & 0x7F) << 14 | (buffer[8] & 0x7F) << 7 | (buffer[9] & 0x7F);
                bool hasFooter = (buffer[5] & 0x10) != 0;
                audioStart = 10 + tagSize + (hasFooter ? 10 : 0);
                ReadId3Tags(buffer, 10 + tagSize, info);
            }

            int frameStart = FindMpegFrame(buffer, audioStart);
            if (frameStart < 0)
            {
                return info;
            }

            int version = (buffer[frameStart + 1] >> 3) & 3;
            int bitrateIndex = (buffer[frameStart + 2] >> 4) & 0xF;
            int sampleRateIndex = (buffer[frameStart + 2] >> 2) & 3;
            int channelMode = (buffer[frameStart + 3] >> 6) & 3;

            int[] bitrateTable;
            int[] sampleRateTable;
            int samplesPerFrame;
            if (version == 3)
            {
                bitrateTable = Mpeg1Layer3Bitrates;
                sampleRateTable = Mpeg1SampleRates;
                samplesPerFrame = Mpeg1SamplesPerFrame;
            }
            else if (version == 2)
            {
                bitrateTable = Mpeg2Layer3Bitrates;
                sampleRateTable = Mpeg2SampleRates;
                samplesPerFrame = Mpeg2SamplesPerFrame;
            }
            else
            {
                bitrateTable = Mpeg2Layer3Bitrates;
                sampleRateTable = Mpeg25SampleRates;
                samplesPerFrame = Mpeg2SamplesPerFrame;
            }

            if (bitrateIndex <= 0 || bitrateIndex >= bitrateTable.Length || sampleRateIndex > 2)
            {
                return info;
            }

            int headerBitrateKbps = bitrateTable[bitrateIndex];
            int sampleRate = sampleRateTable[sampleRateIndex];
            if (sampleRate <= 0)
            {
                return info;
            }

            bool mono = channelMode == 3;
            int sideInfoSize;
            if (version == 3)
            {
                sideInfoSize = mono ? 17 : 32;
            }
            else
            {
                sideInfoSize = mono ? 9 : 17;
            }

            int xingOffset = frameStart + 4 + sideInfoSize;
            info.HeaderBitrateKbps = headerBitrateKbps;

            if (xingOffset + 12 <= buffer.Length)
            {
                bool isXing = buffer[xingOffset] == (byte)'X' && buffer[xingOffset + 1] == (byte)'i'
                    && buffer[xingOffset + 2] == (byte)'n' && buffer[xingOffset + 3] == (byte)'g';
                bool isInfo = buffer[xingOffset] == (byte)'I' && buffer[xingOffset + 1] == (byte)'n'
                    && buffer[xingOffset + 2] == (byte)'f' && buffer[xingOffset + 3] == (byte)'o';
                if (isXing || isInfo)
                {
                    int flags = ReadBigEndian32(buffer, xingOffset + 4);
                    if ((flags & 1) != 0)
                    {
                        int frames = ReadBigEndian32(buffer, xingOffset + 8);
                        if (frames > 0)
                        {
                            info.Duration = TimeSpan.FromSeconds((double)frames * samplesPerFrame / sampleRate);
                        }
                    }
                    // "Info" marks a CBR file that still carries the header, so the frame bitrate stays true
                    if (isXing)
                    {
                        info.HeaderBitrateKbps = 0;
                    }
                }
            }

            if (info.Duration == null && headerBitrateKbps > 0)
            {
                long id3v1Tail = HasId3v1Tag(path, sizeInBytes) ? 128 : 0;
                long audioBytes = sizeInBytes - frameStart - id3v1Tail;
                if (audioBytes > 0)
                {
                    info.Duration = TimeSpan.FromSeconds(audioBytes * 8.0 / (headerBitrateKbps * 1000.0));
                }
            }

            return info;
        }

        private static int FindMpegFrame(byte[] buffer, int from)
        {
            int index = from;
            while (index + 4 <= buffer.Length)
            {
                if (buffer[index] == 0xFF && (buffer[index + 1] & 0xE0) == 0xE0)
                {
                    int version = (buffer[index + 1] >> 3) & 3;
                    int layer = (buffer[index + 1] >> 1) & 3;
                    int bitrateIndex = (buffer[index + 2] >> 4) & 0xF;
                    int sampleRateIndex = (buffer[index + 2] >> 2) & 3;
                    // 1 is the reserved version, 1 is Layer III, 0 and 15 are "free"/"bad", 3 is reserved
                    if (version != 1 && layer == 1 && bitrateIndex > 0 && bitrateIndex < 15 && sampleRateIndex != 3)
                    {
                        return index;
                    }
                }
                index++;
            }
            return -1;
        }

        private static bool HasId3v1Tag(string path, long sizeInBytes)
        {
            if (sizeInBytes < 128)
            {
                return false;
            }
            try
            {
                using (FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    stream.Seek(sizeInBytes - 128, SeekOrigin.Begin);
                    byte[] tail = new byte[3];
                    if (stream.Read(tail, 0, 3) != 3)
                    {
                        return false;
                    }
                    return tail[0] == (byte)'T' && tail[1] == (byte)'A' && tail[2] == (byte)'G';
                }
            }
            catch (IOException)
            {
                return false;
            }
            catch (UnauthorizedAccessException)
            {
                return false;
            }
        }

        /// <summary>ID3v2 frames TIT2/TPE1/TALB/TRCK; a v2.4 frame size is synchsafe, a v2.3 one is plain.</summary>
        private static void ReadId3Tags(byte[] buffer, int tagEnd, MediaInfo info)
        {
            int version = buffer[3];
            int position = 10;
            int end = Math.Min(tagEnd, buffer.Length);
            while (position + 10 <= end)
            {
                byte first = buffer[position];
                if (first == 0)
                {
                    // padding, not a frame
                    break;
                }

                string frameId = Encoding.ASCII.GetString(buffer, position, 4);
                int frameSize;
                if (version == 4)
                {
                    frameSize = (buffer[position + 4] & 0x7F) << 21
                        | (buffer[position + 5] & 0x7F) << 14
                        | (buffer[position + 6] & 0x7F) << 7
                        | (buffer[position + 7] & 0x7F);
                }
                else
                {
                    frameSize = ReadBigEndian32(buffer, position + 4);
                }

                int body = position + 10;
                if (frameSize <= 1 || body + frameSize > buffer.Length)
                {
                    break;
                }

                string? text = null;
                if (frameId == "TIT2" || frameId == "TPE1" || frameId == "TALB" || frameId == "TRCK")
                {
                    text = DecodeId3Text(buffer[body], buffer, body + 1, frameSize - 1);
                }

                if (text != null)
                {
                    switch (frameId)
                    {
                        case "TIT2":
                            info.Title = text;
                            break;
                        case "TPE1":
                            info.Artist = text;
                            break;
                        case "TALB":
                            info.Album = text;
                            break;
                        case "TRCK":
                            info.TrackNumber = text;
                            break;
                    }
                    info.HasTags = true;
                }

                position = body + frameSize;
            }
        }

        private static string DecodeId3Text(byte encoding, byte[] buffer, int offset, int count)
        {
            if (count <= 0)
            {
                return string.Empty;
            }

            string text;
            switch (encoding)
            {
                case 0:
                    text = Encoding.Latin1.GetString(buffer, offset, count);
                    break;
                case 1:
                    text = Encoding.Unicode.GetString(buffer, offset, count);
                    break;
                case 2:
                    text = Encoding.BigEndianUnicode.GetString(buffer, offset, count);
                    break;
                default:
                    text = Encoding.UTF8.GetString(buffer, offset, count);
                    break;
            }
            return CleanTagText(text);
        }

        private static string CleanTagText(string text)
        {
            return text.Replace("\0", string.Empty).Replace("\uFEFF", string.Empty).Trim();
        }

        // ── FLAC ──────────────────────────────────────────────────────────────
        private static MediaInfo? ReadFlac(string path, long sizeInBytes)
        {
            byte[] buffer = ReadWindow(path, 0, HeaderWindowBytes);
            if (buffer.Length < 8 || buffer[0] != (byte)'f' || buffer[1] != (byte)'L' || buffer[2] != (byte)'a' || buffer[3] != (byte)'C')
            {
                return null;
            }

            MediaInfo info = new MediaInfo { ContainerName = "FLAC" };
            int position = 4;
            while (position + 4 <= buffer.Length)
            {
                byte blockType = (byte)(buffer[position] & 0x7F);
                bool isLast = (buffer[position] & 0x80) != 0;
                int length = buffer[position + 1] << 16 | buffer[position + 2] << 8 | buffer[position + 3];
                int body = position + 4;

                if (blockType == 0 && body + 18 <= buffer.Length)
                {
                    ulong packed = ReadBigEndian64(buffer, body + 10);
                    int sampleRate = (int)((packed >> 44) & 0xFFFFF);
                    ulong totalSamples = packed & 0xFFFFFFFFFUL;
                    if (sampleRate > 0 && totalSamples > 0)
                    {
                        info.Duration = TimeSpan.FromSeconds((double)totalSamples / sampleRate);
                    }
                }
                else if (blockType == 4)
                {
                    ReadVorbisComments(buffer, body, length, info);
                }

                position = body + length;
                if (isLast || position <= body)
                {
                    break;
                }
            }

            return info;
        }

        private static void ReadVorbisComments(byte[] buffer, int offset, int length, MediaInfo info)
        {
            int end = Math.Min(offset + length, buffer.Length);
            if (offset + 4 > end)
            {
                return;
            }

            int vendorLength = ReadLittleEndian32(buffer, offset);
            int position = offset + 4 + vendorLength;
            if (position + 4 > end)
            {
                return;
            }

            int commentCount = ReadLittleEndian32(buffer, position);
            position += 4;
            for (int index = 0; index < commentCount; index++)
            {
                if (position + 4 > end)
                {
                    break;
                }
                int commentLength = ReadLittleEndian32(buffer, position);
                position += 4;
                if (commentLength <= 0 || position + commentLength > end)
                {
                    break;
                }

                string comment = Encoding.UTF8.GetString(buffer, position, commentLength);
                position += commentLength;

                int equals = comment.IndexOf('=');
                if (equals <= 0)
                {
                    continue;
                }
                string key = comment.Substring(0, equals).ToUpperInvariant();
                string value = CleanTagText(comment.Substring(equals + 1));
                if (value.Length == 0)
                {
                    continue;
                }

                switch (key)
                {
                    case "TITLE":
                        info.Title = value;
                        break;
                    case "ARTIST":
                        info.Artist = value;
                        break;
                    case "ALBUM":
                        info.Album = value;
                        break;
                    case "TRACKNUMBER":
                        info.TrackNumber = value;
                        break;
                    default:
                        continue;
                }
                info.HasTags = true;
            }
        }

        // ── WAV ───────────────────────────────────────────────────────────────
        private static MediaInfo? ReadWav(string path, long sizeInBytes)
        {
            byte[] buffer = ReadWindow(path, 0, HeaderWindowBytes);
            if (buffer.Length < 12 || buffer[0] != (byte)'R' || buffer[1] != (byte)'I' || buffer[2] != (byte)'F' || buffer[3] != (byte)'F'
                || buffer[8] != (byte)'W' || buffer[9] != (byte)'A' || buffer[10] != (byte)'V' || buffer[11] != (byte)'E')
            {
                return null;
            }

            MediaInfo info = new MediaInfo { ContainerName = "WAV" };
            int byteRate = 0;
            long dataSize = 0;
            int position = 12;
            while (position + 8 <= buffer.Length)
            {
                string chunkId = Encoding.ASCII.GetString(buffer, position, 4);
                int chunkSize = ReadLittleEndian32(buffer, position + 4);
                int body = position + 8;
                if (chunkSize < 0)
                {
                    break;
                }

                if (chunkId == "fmt " && body + 12 <= buffer.Length)
                {
                    byteRate = ReadLittleEndian32(buffer, body + 8);
                }
                else if (chunkId == "data")
                {
                    dataSize = chunkSize;
                    break;
                }

                position = body + chunkSize + (chunkSize & 1);
            }

            if (byteRate > 0 && dataSize > 0)
            {
                info.Duration = TimeSpan.FromSeconds((double)dataSize / byteRate);
                info.HeaderBitrateKbps = byteRate * 8 / 1000;
            }
            return info;
        }

        // ── OGG / Opus ────────────────────────────────────────────────────────
        private static MediaInfo? ReadOgg(string path, long sizeInBytes)
        {
            byte[] head = ReadWindow(path, 0, 16 * 1024);
            byte[] tail = ReadTail(path, sizeInBytes, TailWindowBytes);

            int sampleRate = 0;
            string container = "OGG";
            if (IndexOf(head, Encoding.ASCII.GetBytes("OpusHead"), 0) >= 0)
            {
                // the granule of an Opus stream always counts at 48 kHz
                sampleRate = 48000;
                container = "Opus";
            }
            else
            {
                int vorbis = IndexOf(head, Encoding.ASCII.GetBytes("vorbis"), 0);
                if (vorbis >= 0 && vorbis + 15 <= head.Length)
                {
                    sampleRate = ReadLittleEndian32(head, vorbis + 11);
                    container = "Vorbis";
                }
            }

            if (sampleRate <= 0)
            {
                return null;
            }

            MediaInfo info = new MediaInfo { ContainerName = container };
            int position = LastIndexOf(tail, Encoding.ASCII.GetBytes("OggS"), tail.Length);
            while (position >= 0)
            {
                if (position + 14 <= tail.Length)
                {
                    ulong granule = ReadLittleEndian64(tail, position + 6);
                    if (granule != ulong.MaxValue && granule > 0)
                    {
                        info.Duration = TimeSpan.FromSeconds((double)granule / sampleRate);
                        break;
                    }
                }
                position = LastIndexOf(tail, Encoding.ASCII.GetBytes("OggS"), position);
            }

            return info;
        }

        // ── MP4 / M4A ─────────────────────────────────────────────────────────
        private static MediaInfo? ReadMp4(string path, long sizeInBytes)
        {
            byte[] head = ReadWindow(path, 0, Mp4WindowBytes);
            byte[] tail = ReadTail(path, sizeInBytes, Mp4WindowBytes);
            byte[] marker = Encoding.ASCII.GetBytes("mvhd");

            if (!TryReadMvhd(head, marker, out TimeSpan? fromHead))
            {
                if (!TryReadMvhd(tail, marker, out TimeSpan? fromTail))
                {
                    return new MediaInfo { ContainerName = "MP4" };
                }
                fromHead = fromTail;
            }

            return new MediaInfo { ContainerName = "MP4", Duration = fromHead };
        }

        private static bool TryReadMvhd(byte[] buffer, byte[] marker, out TimeSpan? duration)
        {
            duration = null;
            int position = IndexOf(buffer, marker, 0);
            if (position < 0 || position + 32 > buffer.Length)
            {
                return false;
            }

            byte version = buffer[position + 4];
            long timescale;
            ulong units;
            if (version == 1)
            {
                timescale = ReadBigEndian32(buffer, position + 24);
                units = ReadBigEndian64(buffer, position + 28);
            }
            else
            {
                timescale = ReadBigEndian32(buffer, position + 16);
                units = unchecked((uint)ReadBigEndian32(buffer, position + 20));
            }

            if (timescale <= 0 || units == 0)
            {
                return false;
            }

            duration = TimeSpan.FromSeconds((double)units / timescale);
            return true;
        }

        // ── byte helpers ──────────────────────────────────────────────────────
        private static byte[] ReadWindow(string path, long offset, int count)
        {
            using (FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                if (offset > 0)
                {
                    stream.Seek(offset, SeekOrigin.Begin);
                }
                long available = stream.Length - offset;
                int wanted = (int)Math.Min(count, available < 0 ? 0 : available);
                byte[] buffer = new byte[wanted];
                int read = 0;
                while (read < wanted)
                {
                    int chunk = stream.Read(buffer, read, wanted - read);
                    if (chunk <= 0)
                    {
                        break;
                    }
                    read += chunk;
                }
                if (read == buffer.Length)
                {
                    return buffer;
                }
                byte[] trimmed = new byte[read];
                Array.Copy(buffer, trimmed, read);
                return trimmed;
            }
        }

        private static byte[] ReadTail(string path, long sizeInBytes, int count)
        {
            long offset = Math.Max(0, sizeInBytes - count);
            return ReadWindow(path, offset, count);
        }

        private static int ReadBigEndian32(byte[] buffer, int offset)
        {
            return buffer[offset] << 24 | buffer[offset + 1] << 16 | buffer[offset + 2] << 8 | buffer[offset + 3];
        }

        private static ulong ReadBigEndian64(byte[] buffer, int offset)
        {
            // the halves are read as unsigned: a plain int would sign-extend and turn a large value negative
            ulong high = unchecked((uint)ReadBigEndian32(buffer, offset));
            ulong low = unchecked((uint)ReadBigEndian32(buffer, offset + 4));
            return (high << 32) | low;
        }

        private static int ReadLittleEndian32(byte[] buffer, int offset)
        {
            return buffer[offset] | buffer[offset + 1] << 8 | buffer[offset + 2] << 16 | buffer[offset + 3] << 24;
        }

        private static ulong ReadLittleEndian64(byte[] buffer, int offset)
        {
            ulong low = (uint)ReadLittleEndian32(buffer, offset);
            ulong high = (uint)ReadLittleEndian32(buffer, offset + 4);
            return (high << 32) | low;
        }

        private static int IndexOf(byte[] haystack, byte[] needle, int start)
        {
            if (needle.Length == 0 || haystack.Length < needle.Length)
            {
                return -1;
            }
            int limit = haystack.Length - needle.Length;
            for (int index = Math.Max(0, start); index <= limit; index++)
            {
                bool match = true;
                for (int inner = 0; inner < needle.Length; inner++)
                {
                    if (haystack[index + inner] != needle[inner])
                    {
                        match = false;
                        break;
                    }
                }
                if (match)
                {
                    return index;
                }
            }
            return -1;
        }

        /// <summary>Last occurrence before <paramref name="before"/>; pass the buffer length to search the whole tail.</summary>
        private static int LastIndexOf(byte[] haystack, byte[] needle, int before)
        {
            if (needle.Length == 0 || haystack.Length < needle.Length)
            {
                return -1;
            }
            int start = Math.Min(before, haystack.Length) - needle.Length;
            for (int index = start; index >= 0; index--)
            {
                bool match = true;
                for (int inner = 0; inner < needle.Length; inner++)
                {
                    if (haystack[index + inner] != needle[inner])
                    {
                        match = false;
                        break;
                    }
                }
                if (match)
                {
                    return index;
                }
            }
            return -1;
        }
    }
}
