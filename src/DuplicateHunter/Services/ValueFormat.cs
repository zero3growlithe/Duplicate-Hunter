using System;
using System.Globalization;

namespace DuplicateHunter.Services
{
    /// <summary>Sizes, durations and bitrates as the lists show them.</summary>
    public static class ValueFormat
    {
        public const string Unknown = "\u2014";

        public static string Size(long bytes)
        {
            if (bytes <= 0)
            {
                return Unknown;
            }
            string[] units = { "B", "KB", "MB", "GB", "TB" };
            double value = bytes;
            int unit = 0;
            while (value >= 1024.0 && unit < units.Length - 1)
            {
                value /= 1024.0;
                unit++;
            }
            string text = unit == 0
                ? value.ToString("0", CultureInfo.CurrentCulture)
                : value.ToString("0.0", CultureInfo.CurrentCulture);
            return text + " " + units[unit];
        }

        public static string Duration(TimeSpan? duration)
        {
            if (duration == null)
            {
                return Unknown;
            }
            TimeSpan value = duration.Value;
            if (value.TotalHours >= 1.0)
            {
                return ((int)value.TotalHours).ToString(CultureInfo.CurrentCulture)
                    + ":" + value.Minutes.ToString("00", CultureInfo.CurrentCulture)
                    + ":" + value.Seconds.ToString("00", CultureInfo.CurrentCulture);
            }
            return value.Minutes.ToString(CultureInfo.CurrentCulture)
                + ":" + value.Seconds.ToString("00", CultureInfo.CurrentCulture);
        }

        public static string Bitrate(int kilobitsPerSecond)
        {
            if (kilobitsPerSecond <= 0)
            {
                return Unknown;
            }
            return kilobitsPerSecond.ToString(CultureInfo.CurrentCulture) + " kbps";
        }

        public static string Bitrate(double kilobitsPerSecond)
        {
            if (kilobitsPerSecond <= 0.5)
            {
                return Unknown;
            }
            return kilobitsPerSecond.ToString("0", CultureInfo.CurrentCulture) + " kbps";
        }

        public static string Date(DateTime value)
        {
            if (value.Year <= 1601)
            {
                return Unknown;
            }
            return value.ToString("yyyy-MM-dd HH:mm", CultureInfo.CurrentCulture);
        }

        public static string Percent(double fraction)
        {
            return (fraction * 100.0).ToString("0.#", CultureInfo.CurrentCulture) + "%";
        }
    }
}
