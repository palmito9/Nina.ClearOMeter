using NINA.Astrometry;
using NINA.Astrometry.RiseAndSet;
using NINA.Plugin.ClearOMeter.Settings;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace NINA.Plugin.ClearOMeter.DarkTime {

    public sealed class DarkWindow {

        public DarkWindow(DateTime start, DateTime end) {
            Start = start;
            End = end;
        }

        public DateTime Start { get; }
        public DateTime End { get; }
        public TimeSpan Duration => End - Start;

        public bool Contains(DateTime time) {
            return time >= Start && time < End;
        }
    }

    public sealed class DarkTimeInfo {

        public DarkTimeInfo(bool isDark, DarkWindow window, DateTime now) {
            IsDark = isDark;
            Window = window;
            Now = now;
        }

        public bool IsDark { get; }

        // The window currently in progress when IsDark, otherwise the next one. Null when none was found in the search range.
        public DarkWindow Window { get; }

        public DateTime Now { get; }
        public TimeSpan Remaining => IsDark ? Window.End - Now : TimeSpan.Zero;
        public DateTime? NextStart => IsDark || Window == null ? null : Window.Start;
    }

    // Uses NINA's own twilight rise/set implementation (AstroUtil.Get*NightTimes) with explicit coordinates,
    // so that a manual site override is honoured; NINA's NighttimeCalculator always reads the profile location.
    public class DarkTimeCalculator {
        public const int SearchNights = 7;

        private readonly object lockObj = new object();
        private readonly Dictionary<string, IReadOnlyList<DarkWindow>> cache = new Dictionary<string, IReadOnlyList<DarkWindow>>();

        public static double TwilightAltitude(TwilightDefinition twilight) {
            return twilight switch {
                TwilightDefinition.Civil => -6d,
                TwilightDefinition.Nautical => -12d,
                _ => -18d
            };
        }

        public DarkTimeInfo Calculate(DateTime now, SiteLocation site, TwilightDefinition twilight) {
            var reference = NighttimeCalculator.GetReferenceDate(now);
            var windows = new List<DarkWindow>();
            for (var night = -1; night <= SearchNights; night++) {
                windows.AddRange(WindowsForReferenceDate(reference.AddDays(night), site, twilight));
            }
            var merged = Merge(windows);

            var current = merged.FirstOrDefault(w => w.Contains(now));
            if (current != null) {
                return new DarkTimeInfo(true, current, now);
            }
            return new DarkTimeInfo(false, merged.FirstOrDefault(w => w.Start > now), now);
        }

        // Merged dark windows overlapping [from, to], for chart shading.
        public IReadOnlyList<DarkWindow> WindowsBetween(DateTime from, DateTime to, SiteLocation site, TwilightDefinition twilight) {
            var reference = NighttimeCalculator.GetReferenceDate(from);
            var windows = new List<DarkWindow>();
            for (var night = -1; reference.AddDays(night) <= to; night++) {
                windows.AddRange(WindowsForReferenceDate(reference.AddDays(night), site, twilight));
            }
            return Merge(windows).Where(w => w.End > from && w.Start < to).ToList();
        }

        // Windows for the 24h starting at the reference noon. The rise/set search in NINA looks forward 24h from 'Date'
        // and reports at most one set (dusk) and one rise (dawn).
        public IReadOnlyList<DarkWindow> WindowsForReferenceDate(DateTime referenceDate, SiteLocation site, TwilightDefinition twilight) {
            var key = string.Format(CultureInfo.InvariantCulture, "{0:yyyy-MM-dd}_{1:0.00000}_{2:0.00000}_{3:0}_{4}", referenceDate, site.Latitude, site.Longitude, site.Elevation, twilight);
            lock (lockObj) {
                if (cache.TryGetValue(key, out var cached)) {
                    return cached;
                }
            }

            var riseAndSet = GetRiseAndSet(referenceDate, site, twilight);
            var dayEnd = referenceDate.AddDays(1);
            var windows = new List<DarkWindow>();
            var set = riseAndSet.Set;
            var rise = riseAndSet.Rise;

            if (set.HasValue && rise.HasValue) {
                if (set.Value < rise.Value) {
                    windows.Add(new DarkWindow(set.Value, rise.Value));
                } else {
                    windows.Add(new DarkWindow(referenceDate, rise.Value));
                    windows.Add(new DarkWindow(set.Value, dayEnd));
                }
            } else if (set.HasValue) {
                windows.Add(new DarkWindow(set.Value, dayEnd));
            } else if (rise.HasValue) {
                windows.Add(new DarkWindow(referenceDate, rise.Value));
            } else {
                var observer = new ObserverInfo { Latitude = site.Latitude, Longitude = site.Longitude, Elevation = site.Elevation };
                if (AstroUtil.GetSunAltitude(referenceDate.AddHours(12), observer) < TwilightAltitude(twilight)) {
                    windows.Add(new DarkWindow(referenceDate, dayEnd));
                }
            }

            lock (lockObj) {
                if (cache.Count > 256) {
                    cache.Clear();
                }
                cache[key] = windows;
            }
            return windows;
        }

        private static RiseAndSetEvent GetRiseAndSet(DateTime referenceDate, SiteLocation site, TwilightDefinition twilight) {
            return twilight switch {
                TwilightDefinition.Civil => AstroUtil.GetCivilNightTimes(referenceDate, site.Latitude, site.Longitude, site.Elevation),
                TwilightDefinition.Nautical => AstroUtil.GetNauticalNightTimes(referenceDate, site.Latitude, site.Longitude, site.Elevation),
                _ => AstroUtil.GetNightTimes(referenceDate, site.Latitude, site.Longitude, site.Elevation)
            };
        }

        // Where there is no sunrise to roll over at - a polar summer, a polar night - the night stays current this
        // long after it ends instead. N.I.N.A.'s own time providers fall back to noon; this is the same idea with a
        // window that has no fixed date.
        public static readonly TimeSpan NightStillCurrent = TimeSpan.FromHours(6);

        // Sunrise at or after the given moment: N.I.N.A.'s day rollover for a night that ends at dawn, taken from
        // the same AstroUtil call its NighttimeCalculator uses.
        public DateTime? Sunrise(DateTime after, SiteLocation site) {
            for (var day = 0; day <= 1; day++) {
                var reference = NighttimeCalculator.GetReferenceDate(after).AddDays(day);
                var rise = AstroUtil.GetSunRiseAndSet(reference, site.Latitude, site.Longitude, site.Elevation)?.Rise;
                if (rise.HasValue && rise.Value >= after) {
                    return rise.Value;
                }
            }
            return null;
        }

        // The night a report is about: the one in progress, else the one that has only just ended, else the next.
        // "Only just" runs to the day rollover rather than to dawn, so the whole of a session that ends at first
        // light still reports on the night it spent - and so that the switch happens at the same moment N.I.N.A.
        // considers the day to have changed, instead of at some hour of this plugin's own choosing.
        public static DarkWindow PickNight(IReadOnlyList<DarkWindow> windows, DateTime now, Func<DateTime, DateTime?> dayRollover = null) {
            if (windows == null || windows.Count == 0) {
                return null;
            }
            foreach (var window in windows) {
                if (window.Contains(now)) {
                    return window;
                }
            }
            DarkWindow recent = null;
            DarkWindow next = null;
            foreach (var window in windows) {
                var rollover = dayRollover?.Invoke(window.End) ?? window.End + NightStillCurrent;
                if (window.End <= now && now < rollover) {
                    if (recent == null || window.End > recent.End) {
                        recent = window;
                    }
                } else if (window.Start > now) {
                    if (next == null || window.Start < next.Start) {
                        next = window;
                    }
                }
            }
            return recent ?? next;
        }

        public static IReadOnlyList<DarkWindow> Merge(IEnumerable<DarkWindow> windows) {
            var merged = new List<DarkWindow>();
            foreach (var w in windows.Where(w => w.End > w.Start).OrderBy(w => w.Start)) {
                if (merged.Count > 0 && w.Start <= merged[^1].End) {
                    var last = merged[^1];
                    merged[^1] = new DarkWindow(last.Start, w.End > last.End ? w.End : last.End);
                } else {
                    merged.Add(w);
                }
            }
            return merged;
        }
    }
}
