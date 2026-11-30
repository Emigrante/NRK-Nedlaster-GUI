using System;

namespace NRKLastNed.Core.Models
{
    /// <summary>
    /// Hvor hardt GPU-en skal belastes ved rekoding.
    /// Begrensningen angis som maks hastighet i forhold til sanntid (f.eks. x8 = åtte ganger avspillingshastighet),
    /// og håndheves med FFmpeg sin -readrate.
    /// </summary>
    public static class GpuUsageLevels
    {
        public const string Low = "Low";
        public const string Medium = "Medium";
        public const string High = "High";

        /// <summary>
        /// Maks rekodingshastighet (ganger sanntid). null = ubegrenset.
        /// Merk: med gjeldende FFmpeg-bygg faller -readrate fra ca. x9 og oppover til ~x1.7, så hold verdiene under det.
        /// </summary>
        public static double? MaxSpeed(string? level) => Normalize(level) switch
        {
            Low => 3,
            Medium => 8,
            _ => null
        };

        public static string DisplayName(string? level) => Normalize(level) switch
        {
            Low => "Lav",
            Medium => "Middels",
            _ => "Høy"
        };

        public static string Description(string? level) => MaxSpeed(level) is double max
            ? $"{DisplayName(level)} (maks x{max:0})"
            : $"{DisplayName(level)} (ubegrenset)";

        public static string Normalize(string? level)
        {
            if (string.Equals(level, Low, StringComparison.OrdinalIgnoreCase)) return Low;
            if (string.Equals(level, Medium, StringComparison.OrdinalIgnoreCase)) return Medium;
            return High;
        }
    }
}
