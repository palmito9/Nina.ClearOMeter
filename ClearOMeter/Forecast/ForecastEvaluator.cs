using NINA.Plugin.ClearOMeter.Settings;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace NINA.Plugin.ClearOMeter.Forecast {

    public sealed class ForecastThresholds {

        public ForecastThresholds(double maxCloudCover, double maxPrecipitationProbability, double overcastCloudCover,
                bool usePrecipitationProbability = true, CloudCoverMetric metric = CloudCoverMetric.CombinedLayers) {
            MaxCloudCover = maxCloudCover;
            MaxPrecipitationProbability = maxPrecipitationProbability;
            OvercastCloudCover = overcastCloudCover;
            UsePrecipitationProbability = usePrecipitationProbability;
            Metric = metric;
        }

        public CloudCoverMetric Metric { get; }

        public double MaxCloudCover { get; }
        public double MaxPrecipitationProbability { get; }
        public double OvercastCloudCover { get; }

        // False for models that do not serve precipitation probability: the threshold is then not applied,
        // instead of every hour failing on a missing value.
        public bool UsePrecipitationProbability { get; }
    }

    public sealed class ClearRunResult {

        public ClearRunResult(bool isClear, DateTime windowStartUtc, int requiredHours, IReadOnlyList<ForecastHour> checkedHours, string reason) {
            IsClear = isClear;
            WindowStartUtc = windowStartUtc;
            RequiredHours = requiredHours;
            CheckedHours = checkedHours;
            Reason = reason;
        }

        public bool IsClear { get; }
        public DateTime WindowStartUtc { get; }
        public int RequiredHours { get; }
        public IReadOnlyList<ForecastHour> CheckedHours { get; }
        public string Reason { get; }
    }

    public static class ForecastEvaluator {

        // How much of the high layer counts towards the cloud an hour is judged on, for the metric that weights it.
        public const double HighCloudWeight = 0.5d;

        // How much each layer actually moves the sky sensor, measured on three years of recorded hours by
        // regressing the reading against the three layer fractions: low 1.00, mid 0.49, high 0.09. Cirrus barely
        // registers - hours with 100% high cloud and nothing below read within a degree of a clear sky - and mid
        // cloud is worth about half of low. Scored the way the plugin is judged, clear against overcast with the
        // class sizes balanced, these weights place 94.2% of confident hours correctly where low + mid + half of
        // high places 89.5%, and they catch 91.9% of overcast hours against 83.6%.
        public const double MeasuredMidWeight = 0.5d;
        public const double MeasuredHighWeight = 0.1d;

        public static bool HasRequiredData(ForecastHour hour, ForecastThresholds thresholds) {
            return hour != null && EffectiveCloud(hour, thresholds.Metric).HasValue
                && (!thresholds.UsePrecipitationProbability || hour.PrecipitationProbability.HasValue);
        }

        // The cloud number an hour is judged on. Layer-based metrics fall back to the model total when the model does
        // not serve layers, so a model without them still works rather than reporting missing data for every hour.
        public static double? EffectiveCloud(ForecastHour hour, CloudCoverMetric metric) {
            if (hour == null) {
                return null;
            }
            switch (metric) {
                // Some models serve the three layers and no total of their own (Meteo-France AROME HD), so the layers
                // stand in for it rather than the hour counting as having no forecast at all - which fails closed and
                // would leave such a model permanently "not clear".
                case CloudCoverMetric.ModelTotal:
                    return hour.CloudCover ?? (hour.HasLayers ? Combine(hour.CloudCoverLow, hour.CloudCoverMid, hour.CloudCoverHigh) : (double?)null);

                // Cirrus counts, but only half. Low and mid cloud shut the sky; high cloud is ice crystals you can
                // often see bright targets straight through, and an IR sensor barely registers it - but a sky full
                // of it is not a clear sky either. Counting it at half agrees with the recorded hours better than
                // counting it fully (the model's own total) or not at all, and gives the steadiest baseline of the
                // three. Measured in BacktestTests against a station's own readings.
                case CloudCoverMetric.LowMidHalfHigh:
                    if (!hour.HasLayers) {
                        return hour.CloudCover;
                    }
                    return Combine(hour.CloudCoverLow, hour.CloudCoverMid, hour.CloudCoverHigh * HighCloudWeight);

                // The weights above, rather than the round numbers that were guessed before them.
                case CloudCoverMetric.LowHalfMidTenthHigh:
                    if (!hour.HasLayers) {
                        return hour.CloudCover;
                    }
                    return Combine(hour.CloudCoverLow, hour.CloudCoverMid * MeasuredMidWeight,
                                   hour.CloudCoverHigh * MeasuredHighWeight);

                case CloudCoverMetric.LowAndMid:
                    if (!hour.CloudCoverLow.HasValue && !hour.CloudCoverMid.HasValue) {
                        return hour.CloudCover;
                    }
                    return Combine(hour.CloudCoverLow, hour.CloudCoverMid, null);

                case CloudCoverMetric.LowOnly:
                    return hour.CloudCoverLow ?? hour.CloudCover;

                case CloudCoverMetric.MidOnly:
                    return hour.CloudCoverMid ?? hour.CloudCover;

                case CloudCoverMetric.HighOnly:
                    return hour.CloudCoverHigh ?? hour.CloudCover;

                default:
                    if (!hour.HasLayers) {
                        return hour.CloudCover;
                    }
                    return Combine(hour.CloudCoverLow, hour.CloudCoverMid, hour.CloudCoverHigh);
            }
        }

        // Random overlap: two half-covered layers leave a quarter of the sky clear, not a half.
        private static double Combine(double? low, double? mid, double? high) {
            var clear = 1d;
            foreach (var layer in new[] { low, mid, high }) {
                if (layer.HasValue) {
                    clear *= 1d - (Math.Clamp(layer.Value, 0d, 100d) / 100d);
                }
            }
            return Math.Round((1d - clear) * 100d, 1);
        }

        public static SkyState Classify(ForecastHour hour, ForecastThresholds thresholds) {
            if (!HasRequiredData(hour, thresholds)) {
                return SkyState.Unknown;
            }
            var cloud = EffectiveCloud(hour, thresholds.Metric).Value;
            if (cloud >= thresholds.OvercastCloudCover) {
                return SkyState.Overcast;
            }
            var precipOk = !thresholds.UsePrecipitationProbability || hour.PrecipitationProbability.Value <= thresholds.MaxPrecipitationProbability;
            if (cloud <= thresholds.MaxCloudCover && precipOk) {
                return SkyState.Clear;
            }
            return SkyState.Cloudy;
        }

        public static SkyState Worst(SkyState a, SkyState b) {
            return Badness(a) >= Badness(b) ? a : b;
        }

        public static int Badness(SkyState state) {
            return state switch {
                SkyState.Clear => 0,
                SkyState.Cloudy => 1,
                SkyState.Overcast => 2,
                _ => 3
            };
        }

        // Near-term forecast state used by the live blend: the worse of the hour slot containing 'nowUtc' and the next one.
        public static SkyState NearTerm(ForecastSnapshot snapshot, DateTime nowUtc, ForecastThresholds thresholds) {
            if (snapshot == null || !snapshot.IsValid) {
                return SkyState.Unknown;
            }
            var current = Classify(snapshot.HourAt(nowUtc), thresholds);
            var next = Classify(snapshot.HourAt(nowUtc.AddHours(1)), thresholds);
            return Worst(current, next);
        }

        // Requires 'requiredHours' consecutive clear hourly slots, starting with the slot that contains 'windowStartUtc'.
        // An hour slot [t, t+1h) counts from the moment it starts, so the hour in progress is included.
        // Missing slots, gaps or null values fail the check (fail closed), as in the prototype.
        public static ClearRunResult EvaluateRun(ForecastSnapshot snapshot, DateTime windowStartUtc, int requiredHours, ForecastThresholds thresholds) {
            if (snapshot == null) {
                return new ClearRunResult(false, windowStartUtc, requiredHours, Array.Empty<ForecastHour>(), "No forecast available");
            }
            if (!snapshot.IsValid) {
                return new ClearRunResult(false, windowStartUtc, requiredHours, Array.Empty<ForecastHour>(), $"Forecast fetch failed: {snapshot.Error}");
            }
            if (requiredHours < 1) {
                return new ClearRunResult(false, windowStartUtc, requiredHours, Array.Empty<ForecastHour>(), "Required clear hours must be at least 1");
            }

            var slotStart = new DateTime(windowStartUtc.Year, windowStartUtc.Month, windowStartUtc.Day, windowStartUtc.Hour, 0, 0, DateTimeKind.Utc);
            var checkedHours = new List<ForecastHour>(requiredHours);
            for (var i = 0; i < requiredHours; i++) {
                var expected = slotStart.AddHours(i);
                var hour = snapshot.Hours.FirstOrDefault(h => h.StartUtc == expected);
                if (hour == null) {
                    return new ClearRunResult(false, windowStartUtc, requiredHours, checkedHours,
                        $"No forecast slot for {expected.ToLocalTime():yyyy-MM-dd HH:mm} (beyond requested range)");
                }
                checkedHours.Add(hour);
                if (!HasRequiredData(hour, thresholds)) {
                    return new ClearRunResult(false, windowStartUtc, requiredHours, checkedHours,
                        $"Forecast data missing for {expected.ToLocalTime():yyyy-MM-dd HH:mm} (beyond model horizon or gap in data)");
                }
            }

            var bad = checkedHours.Where(h => Classify(h, thresholds) != SkyState.Clear).ToList();
            var reason = bad.Count == 0
                ? $"{requiredHours}h clear from {slotStart.ToLocalTime():yyyy-MM-dd HH:mm}"
                : $"{bad.Count} of {requiredHours}h above threshold, first at {bad[0].StartUtc.ToLocalTime():HH:mm} (cloud {EffectiveCloud(bad[0], thresholds.Metric):0}%, precip {bad[0].PrecipitationProbability:0}%)";
            return new ClearRunResult(bad.Count == 0, windowStartUtc, requiredHours, checkedHours, reason);
        }

        // Is there a run of 'requiredHours' consecutive clear hours anywhere between 'fromUtc' and 'toUtc'?
        // Slots are whole hours; a run must fit entirely inside the window. Returns the first such run.
        public static ClearRunResult FindClearRun(ForecastSnapshot snapshot, DateTime fromUtc, DateTime toUtc, int requiredHours, ForecastThresholds thresholds) {
            if (snapshot == null) {
                return new ClearRunResult(false, fromUtc, requiredHours, Array.Empty<ForecastHour>(), "No forecast available");
            }
            if (!snapshot.IsValid) {
                return new ClearRunResult(false, fromUtc, requiredHours, Array.Empty<ForecastHour>(), $"Forecast fetch failed: {snapshot.Error}");
            }
            if (requiredHours < 1) {
                return new ClearRunResult(false, fromUtc, requiredHours, Array.Empty<ForecastHour>(), "Required clear hours must be at least 1");
            }

            var firstSlot = new DateTime(fromUtc.Year, fromUtc.Month, fromUtc.Day, fromUtc.Hour, 0, 0, DateTimeKind.Utc);
            var slots = snapshot.Hours.Where(h => h.StartUtc >= firstSlot && h.EndUtc <= toUtc.AddMinutes(1)).OrderBy(h => h.StartUtc).ToList();

            var run = new List<ForecastHour>();
            var gaps = 0;
            foreach (var hour in slots) {
                var continues = run.Count == 0 || hour.StartUtc == run[^1].StartUtc.AddHours(1);
                if (!continues) {
                    run.Clear();
                }
                if (Classify(hour, thresholds) == SkyState.Clear) {
                    run.Add(hour);
                    if (run.Count >= requiredHours) {
                        return new ClearRunResult(true, run[0].StartUtc, requiredHours, run.ToList(),
                            $"{requiredHours}h clear from {run[0].StartUtc.ToLocalTime():ddd HH:mm}");
                    }
                } else {
                    if (!HasRequiredData(hour, thresholds)) {
                        gaps++;
                    }
                    run.Clear();
                }
            }

            var longest = LongestClearRun(slots, thresholds);
            var reason = slots.Count == 0
                ? $"No forecast hours between {fromUtc.ToLocalTime():ddd HH:mm} and {toUtc.ToLocalTime():ddd HH:mm}"
                : $"Longest clear stretch is {longest}h of the {requiredHours}h needed, within {slots.Count}h checked"
                    + (gaps > 0 ? $" ({gaps}h missing data)" : string.Empty);
            return new ClearRunResult(false, fromUtc, requiredHours, slots, reason);
        }

        public static int LongestClearRun(IReadOnlyList<ForecastHour> slots, ForecastThresholds thresholds) {
            var best = 0;
            var current = 0;
            ForecastHour previous = null;
            foreach (var hour in slots) {
                if (previous != null && hour.StartUtc != previous.StartUtc.AddHours(1)) {
                    current = 0;
                }
                current = Classify(hour, thresholds) == SkyState.Clear ? current + 1 : 0;
                best = Math.Max(best, current);
                previous = hour;
            }
            return best;
        }

        public static string Report(ClearRunResult result, ForecastThresholds thresholds) {
            var sb = new StringBuilder();
            sb.AppendLine($"Checked {result.CheckedHours.Count}h window starting {result.WindowStartUtc.ToLocalTime():yyyy-MM-dd HH:mm}: {(result.IsClear ? "GO" : "NO-GO")} - {result.Reason}");
            foreach (var h in result.CheckedHours) {
                var flag = Classify(h, thresholds) == SkyState.Clear ? "" : "  <-- exceeds threshold";
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  {0:HH:mm}  cloud={1,3}%  precip_prob={2,3}%{3}",
                    h.StartUtc.ToLocalTime(), EffectiveCloud(h, thresholds.Metric)?.ToString("0", CultureInfo.InvariantCulture) ?? "n/a", h.PrecipitationProbability?.ToString("0", CultureInfo.InvariantCulture) ?? "n/a", flag));
            }
            return sb.ToString();
        }
    }
}
