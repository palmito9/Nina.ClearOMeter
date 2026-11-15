using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace NINA.Plugin.ClearOMeter.Notifications {

    // Everything the report line can show. NaN means "the device does not report it", and that part is left out
    // rather than printed as a blank or a zero.
    public sealed record ConditionsData {
        public double SunAltitude { get; init; } = double.NaN;
        public double MoonIllumination { get; init; } = double.NaN;   // 0..1
        public double MoonAltitude { get; init; } = double.NaN;
        public bool MoonRising { get; init; }
        public bool MoonWaxing { get; init; }
        public double SkyQuality { get; init; } = double.NaN;         // mag/arcsec2
        public double CloudCover { get; init; } = double.NaN;         // %
        public double SkyTemperature { get; init; } = double.NaN;     // C
        public double Temperature { get; init; } = double.NaN;        // C
        public double DewPoint { get; init; } = double.NaN;           // C
        public double Humidity { get; init; } = double.NaN;           // %
        public double WindSpeed { get; init; } = double.NaN;          // m/s, as N.I.N.A. reports it
        public double WindGust { get; init; } = double.NaN;           // m/s
    }

    // Formats the one-line conditions report sent to Discord and friends, in the shape the user already uses:
    //
    //   Sun 35deg  Moon 48.1% up 2.4deg  -  SQM 19.37  -  cloud 2.83% sky -14C  -  12C dew 13.5C  50%  -  wind/gust
    //
    // The sun is only shown while it is above astronomical twilight, because after that it is not news.
    public static class ConditionsReport {
        public const double SunHiddenBelowAltitude = -18d;
        public const string Separator = "  —  ";
        private const double MetersPerSecondToKmh = 3.6d;

        public static string Format(ConditionsData data) {
            var parts = new List<string>();

            // Sun and moon share the first section, separated by spaces rather than a dash, as in the original layout.
            var sky = new List<string>();
            if (!double.IsNaN(data.SunAltitude) && data.SunAltitude > SunHiddenBelowAltitude) {
                sky.Add($"☀️ `{Round(data.SunAltitude, 0)}°`");
            }
            var moon = Moon(data);
            if (moon != null) {
                sky.Add(moon);
            }
            if (sky.Count > 0) {
                parts.Add(string.Join("  ", sky));
            }

            if (!double.IsNaN(data.SkyQuality)) {
                parts.Add($"💡 `{Round(data.SkyQuality, 2)}mag/arcsec²`");
            }

            var clouds = Sky(data);
            if (clouds != null) {
                parts.Add(clouds);
            }

            var ambient = Ambient(data);
            if (ambient != null) {
                parts.Add(ambient);
            }

            var wind = Wind(data);
            if (wind != null) {
                parts.Add(wind);
            }

            return string.Join(Separator, parts);
        }

        // The user's own icon scheme: the phase glyph follows illumination, in the waxing or waning set.
        public static string MoonIcon(double illumination, bool waxing) {
            if (double.IsNaN(illumination)) {
                return string.Empty;
            }
            if (illumination <= 0.125) {
                return "🌑";                      // new
            }
            if (illumination >= 0.875) {
                return "🌕";                      // full
            }
            if (illumination <= 0.375) {
                return waxing ? "🌒" : "🌘";
            }
            if (illumination <= 0.625) {
                return waxing ? "🌓" : "🌗";
            }
            return waxing ? "🌔" : "🌖";
        }

        private static string Moon(ConditionsData data) {
            if (double.IsNaN(data.MoonIllumination)) {
                return null;
            }
            var text = new StringBuilder();
            text.Append(MoonIcon(data.MoonIllumination, data.MoonWaxing));
            text.Append(" `");
            text.Append(Round(data.MoonIllumination * 100d, 1));
            text.Append('%');
            if (!double.IsNaN(data.MoonAltitude)) {
                text.Append(data.MoonRising ? " ↑" : " ↓");
                text.Append(Round(data.MoonAltitude, 1));
                text.Append('°');
            }
            text.Append('`');
            return text.ToString();
        }

        private static string Sky(ConditionsData data) {
            if (double.IsNaN(data.CloudCover) && double.IsNaN(data.SkyTemperature)) {
                return null;
            }
            var text = new StringBuilder("☁️ `");
            if (!double.IsNaN(data.CloudCover)) {
                text.Append(Round(data.CloudCover, 2)).Append('%');
            }
            if (!double.IsNaN(data.SkyTemperature)) {
                if (!double.IsNaN(data.CloudCover)) {
                    text.Append("  ");
                }
                text.Append("🌡️").Append(Round(data.SkyTemperature, 0)).Append("°C");
            }
            return text.Append('`').ToString();
        }

        private static string Ambient(ConditionsData data) {
            if (double.IsNaN(data.Temperature) && double.IsNaN(data.Humidity)) {
                return null;
            }
            var text = new StringBuilder();
            if (!double.IsNaN(data.Temperature)) {
                text.Append("🌡️ `").Append(Round(data.Temperature, 0)).Append("°C");
                // Not the dew point itself: how many degrees are left before the air reaches it.
                if (!double.IsNaN(data.DewPoint)) {
                    text.Append(" 🔺").Append(Round(data.Temperature - data.DewPoint, 1)).Append("°C");
                }
                text.Append('`');
            }
            if (!double.IsNaN(data.Humidity)) {
                if (text.Length > 0) {
                    text.Append(' ');
                }
                text.Append("💧 `").Append(Round(data.Humidity, 0)).Append("%`");
            }
            return text.ToString();
        }

        private static string Wind(ConditionsData data) {
            if (double.IsNaN(data.WindSpeed) && double.IsNaN(data.WindGust)) {
                return null;
            }
            var text = new StringBuilder("🚩 `");
            if (!double.IsNaN(data.WindSpeed)) {
                text.Append(Round(data.WindSpeed * MetersPerSecondToKmh, 1)).Append("km/h");
            }
            if (!double.IsNaN(data.WindGust)) {
                if (!double.IsNaN(data.WindSpeed)) {
                    text.Append(' ');
                }
                text.Append("🌪️").Append(Round(data.WindGust * MetersPerSecondToKmh, 1)).Append("km/h");
            }
            return text.Append('`').ToString();
        }

        private static string Round(double value, int decimals) {
            return Math.Round(value, decimals).ToString("0.##", CultureInfo.InvariantCulture);
        }
    }
}
