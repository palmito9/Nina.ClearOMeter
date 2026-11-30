using NINA.Plugin.ClearOMeter.Forecast;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace NINA.Plugin.ClearOMeter.Notifications {

    // Formats the forecast for a chat message: a headline, then the night's cloud cover drawn as a bar strip with an
    // hour ruler under it.
    //
    //   🌤️ `MeteoSwiss ICON`  —  🕐 `20:41 → 05:12`  —  ☀️ `4h clear from 21:00`
    //   `▁▁▃▇▇▂▁▁▁`
    //   `20    23    02`
    //
    // Both strip lines are wrapped in backticks so the client renders them monospaced and the ruler lines up with the
    // bars, the same convention the conditions report already uses for its values.
    public static class ForecastReport {
        public const int MaxHours = 24;

        // As wide as a phone will show a chat line without reflowing it. The cap has to be on the whole rendered
        // line rather than on the bars alone: a reflowed line puts the clock times under the wrong bars, which is
        // the one failure the monospace convention exists to prevent.
        public const int MaxWidth = 38;

        // The ruler is the longer of the two lines - the lead cell, a cell per bar, then the last label hanging
        // off the end - so the bars get whatever is left once those two are paid for.
        public const int MaxBars = MaxWidth - LeadPad - LabelWidth;

        // Eight block heights, so each bar covers 12.5% of cloud cover.
        private const string Levels = "▁▂▃▄▅▆▇█";

        // Sub-hour bars, linearly interpolated, so the strip reads as a curve rather than a staircase. Dropped back
        // to two and then one as the window grows, so a long window never wraps.
        public static int BarsPerHour(int hours) {
            if (hours <= 0) {
                return 1;
            }
            if (hours * 3 <= MaxBars) {
                return 3;
            }
            return hours * 2 <= MaxBars ? 2 : 1;
        }

        public const int LabelWidth = 5;   // HH:mm

        // One cell before the first bar, on both lines so they stay aligned. It gives the mark somewhere to sit
        // when the night has not begun - a strip for a night still to come is worth telling apart from one in
        // progress, and the same goes at the other end for a night already spent.
        public const int LeadPad = 1;

        // Where the night has got to. One cell wide, from the same family of drawing characters as the bars, so it
        // cannot disturb the monospace grid the ruler depends on.
        public const char NowMark = '▲';

        // A label needs one more character of bar than its own width, so two labels never touch.
        public static int RulerEveryHours(int barsPerHour) {
            return barsPerHour >= 2 ? 3 : 6;   // 6 or 9 bars apart, against a label of 5
        }

        public static string Format(ForecastSnapshot snapshot, ForecastThresholds thresholds,
                DateTime fromLocal, DateTime toLocal, string modelName) {
            if (snapshot == null) {
                return "🌤️ `no forecast yet`";
            }
            if (!snapshot.IsValid) {
                return $"🌤️ `forecast unavailable` {snapshot.Error}";
            }

            var hours = Within(snapshot, fromLocal, toLocal);
            if (hours.Count == 0) {
                return $"🌤️ `{modelName}`{ConditionsReport.Separator}`no forecast for {fromLocal:HH:mm} → {toLocal:HH:mm}`";
            }

            var headline = new List<string> {
                $"🌤️ `{modelName}`",
                $"🕐 `{fromLocal:ddd HH:mm} → {toLocal:HH:mm}`",
                Clear(snapshot, thresholds, fromLocal, toLocal)
            };
            var rain = Rain(hours, thresholds);
            if (rain != null) {
                headline.Add(rain);
            }

            var perHour = BarsPerHour(hours.Count);
            // Both strip lines carry a mark, outside the code span so it cannot disturb the monospace cells. They
            // have to be the same width as each other, or the two code spans start at different offsets and the
            // clock times stop sitting over the bars they belong to - which is why the ruler is marked as well.
            return string.Join(ConditionsReport.Separator, headline)
                + "\n☁️ `" + new string(' ', LeadPad) + Bars(hours, thresholds, perHour) + "`"
                + "\n🕐 `" + Ruler(hours, perHour, NowIndex(hours, DateTime.UtcNow, perHour)) + "`";
        }

        // The hours the strip is drawn from: those overlapping the window, capped so the strip stays one line.
        public static IReadOnlyList<ForecastHour> Within(ForecastSnapshot snapshot, DateTime fromLocal, DateTime toLocal) {
            return snapshot.Hours
                .Where(h => h.EndUtc.ToLocalTime() > fromLocal && h.StartUtc.ToLocalTime() < toLocal)
                .Take(MaxHours)
                .ToList();
        }

        public static string Bars(IReadOnlyList<ForecastHour> hours, ForecastThresholds thresholds, int barsPerHour = 1) {
            var bars = new StringBuilder(hours.Count * barsPerHour);
            foreach (var value in Smooth(hours, thresholds, barsPerHour)) {
                // An hour the model has no number for is a gap in the strip, not a zero.
                bars.Append(value.HasValue ? Levels[Level(value.Value)] : '·');
            }
            return bars.ToString();
        }

        // One value per bar: each hour's own number, then the steps between it and the next hour. The last hour has
        // nothing to run towards, so it holds its value to the end.
        public static IReadOnlyList<double?> Smooth(IReadOnlyList<ForecastHour> hours, ForecastThresholds thresholds, int barsPerHour) {
            var values = hours.Select(h => ForecastEvaluator.EffectiveCloud(h, thresholds.Metric)).ToList();
            var smoothed = new List<double?>(values.Count * barsPerHour);
            for (var i = 0; i < values.Count; i++) {
                var current = values[i];
                var next = i + 1 < values.Count ? values[i + 1] : current;
                for (var step = 0; step < barsPerHour; step++) {
                    if (!current.HasValue) {
                        smoothed.Add(null);
                    } else if (!next.HasValue || step == 0) {
                        smoothed.Add(current);
                    } else {
                        smoothed.Add(current.Value + ((next.Value - current.Value) * step / barsPerHour));
                    }
                }
            }
            return smoothed;
        }

        public static int Level(double cloudCover) {
            var level = (int)Math.Floor(cloudCover / 100d * Levels.Length);
            return Math.Min(Levels.Length - 1, Math.Max(0, level));
        }

        // Clock times under the bars they belong to. Labels land on round hours - 21:00, 00:00, 03:00 - rather than
        // counting from the start of the window, so the ruler reads like a clock.
        public static string Ruler(IReadOnlyList<ForecastHour> hours, int barsPerHour = 1, int nowIndex = -1) {
            // Room for the last label to overhang the end of the strip. The hour it belongs to is only a few bars
            // wide, so demanding that the whole label fit inside them drops the label for the end of the night -
            // which is the one time worth reading. Its first character still sits over its own bar.
            var width = LeadPad + (hours.Count * barsPerHour) + LabelWidth;
            var ruler = new char[width];
            for (var i = 0; i < width; i++) {
                ruler[i] = ' ';
            }
            var every = RulerEveryHours(barsPerHour);
            for (var i = 0; i < hours.Count; i++) {
                var local = hours[i].StartUtc.ToLocalTime();
                if (local.Hour % every != 0) {
                    continue;
                }
                var at = LeadPad + (i * barsPerHour);
                var label = local.ToString("HH:mm", CultureInfo.InvariantCulture);
                for (var c = 0; c < label.Length; c++) {
                    ruler[at + c] = label[c];
                }
            }

            // Placed after the labels, and beside one rather than through it. A clock time is five cells of a
            // nine-cell period, so the mark lands on one more often than not; overwriting would cost a label every
            // time, and a label two cells from the mark still says what time it is.
            var mark = PlaceMark(ruler, nowIndex);
            if (mark >= 0) {
                ruler[mark] = NowMark;
            }
            return new string(ruler).TrimEnd();
        }

        private static int PlaceMark(char[] ruler, int index) {
            if (index < 0 || index >= ruler.Length) {
                return -1;
            }
            if (ruler[index] == ' ') {
                return index;
            }
            var start = index;
            while (start > 0 && ruler[start - 1] != ' ') {
                start--;
            }
            var end = index;
            while (end + 1 < ruler.Length && ruler[end + 1] != ' ') {
                end++;
            }
            // Past the middle of the label it landed on, the moment belongs after that time rather than before it.
            var after = index - start >= (end - start + 1) / 2;
            foreach (var candidate in after ? new[] { end + 1, start - 1 } : new[] { start - 1, end + 1 }) {
                if (candidate >= 0 && candidate < ruler.Length && ruler[candidate] == ' ') {
                    return candidate;
                }
            }
            return -1;
        }

        // Which bar "now" falls on. Before the strip it is the lead cell and after it the cell past the last bar,
        // so a report always says where the night stands relative to the moment it was sent: the mark ahead of the
        // strip means the night is still to come, behind it means the night is over.
        public static int NowIndex(IReadOnlyList<ForecastHour> hours, DateTime nowUtc, int barsPerHour) {
            if (hours.Count == 0) {
                return -1;
            }
            var bars = hours.Count * barsPerHour;
            if (nowUtc < hours[0].StartUtc) {
                return 0;
            }
            if (nowUtc >= hours[hours.Count - 1].EndUtc) {
                return LeadPad + bars;
            }
            var index = (int)Math.Floor((nowUtc - hours[0].StartUtc).TotalHours * barsPerHour);
            return LeadPad + Math.Min(index, bars - 1);
        }

        private static string Clear(ForecastSnapshot snapshot, ForecastThresholds thresholds, DateTime fromLocal, DateTime toLocal) {
            // Shared with the chart, so the message and the shaded windows can never disagree.
            var stretches = ForecastChart.ClearStretches(snapshot, fromLocal, toLocal, thresholds);
            if (stretches.Count == 0) {
                return "☁️ `no clear hours`";
            }
            var longest = stretches.OrderByDescending(s => s.end - s.start).First();
            var length = (longest.end - longest.start).TotalHours;
            return $"☀️ `{length:0.#}h clear from {longest.start:HH:mm}`";
        }

        private static string Rain(IReadOnlyList<ForecastHour> hours, ForecastThresholds thresholds) {
            if (!thresholds.UsePrecipitationProbability) {
                return null;
            }
            var peak = hours.Where(h => h.PrecipitationProbability.HasValue)
                .OrderByDescending(h => h.PrecipitationProbability.Value)
                .FirstOrDefault();
            if (peak == null || peak.PrecipitationProbability.Value <= thresholds.MaxPrecipitationProbability) {
                return null;
            }
            return $"💧 `{peak.PrecipitationProbability.Value:0}% at {peak.StartUtc.ToLocalTime():HH:mm}`";
        }
    }
}
