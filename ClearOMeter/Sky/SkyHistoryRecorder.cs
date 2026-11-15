using NINA.Astrometry;
using NINA.Core.Utility;
using NINA.Plugin.ClearOMeter.Forecast;
using NINA.Plugin.ClearOMeter.Settings;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace NINA.Plugin.ClearOMeter.Sky {

    // Aggregates live samples into hourly records and later labels them with Open-Meteo's model cloud cover for that hour,
    // every layer of it. History is only what is captured while NINA runs. An hour is kept when it has enough coverage
    // and no rain was reported, day or night: the sun altitude is stored with it, and which daytime hours the calibration
    // may use is decided there, by ambient temperature.
    public sealed class SkyHistoryRecorder {
        public const int MinSamplesPerHour = 20;
        public static readonly TimeSpan MinCoveragePerHour = TimeSpan.FromMinutes(30);
        public const double MaxSunAltitude = -6d;
        public static readonly TimeSpan LabelInterval = TimeSpan.FromMinutes(30);
        public static readonly TimeSpan GiveUpNullLabelAfter = TimeSpan.FromDays(3);

        private readonly ClearOMeterSettings settings;
        private readonly ForecastService forecastService;
        private readonly object lockObj = new object();
        private readonly List<SkySample> bucket = new List<SkySample>();
        private DateTime bucketHourUtc = DateTime.MinValue;
        private DateTime lastLabelUtc = DateTime.MinValue;
        private SkyHistoryStore store;

        public SkyHistoryRecorder(ClearOMeterSettings settings, ForecastService forecastService) {
            this.settings = settings;
            this.forecastService = forecastService;
            OpenStore();
        }

        public event EventHandler HistoryChanged;

        public SkyHistoryStore Store => store;

        public int SamplesThisHour {
            get {
                lock (lockObj) {
                    return bucket.Count;
                }
            }
        }

        public static string HistoryPath(Guid profileId) {
            return Path.Combine(CoreUtil.APPLICATIONTEMPPATH, "Clear-O-Meter", profileId.ToString(), "sky-history.csv");
        }

        public void OpenStore() {
            lock (lockObj) {
                store = new SkyHistoryStore(HistoryPath(settings.ProfileId));
                bucket.Clear();
                bucketHourUtc = DateTime.MinValue;
                lastLabelUtc = DateTime.MinValue;
            }
            HistoryChanged?.Invoke(this, EventArgs.Empty);
        }

        public void Reset() {
            store.Clear();
            HistoryChanged?.Invoke(this, EventArgs.Empty);
        }

        public void OnSample(object sender, SkySample sample) {
            if (double.IsNaN(sample.Sky)) {
                return;
            }
            SkyHistoryRecord finished = null;
            lock (lockObj) {
                var hour = TruncateToHour(sample.Utc);
                if (hour != bucketHourUtc) {
                    finished = Aggregate(bucketHourUtc, bucket, settings.Site);
                    bucket.Clear();
                    bucketHourUtc = hour;
                }
                bucket.Add(sample);
            }
            if (finished != null) {
                store.Add(finished);
                HistoryChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        public static SkyHistoryRecord Aggregate(DateTime hourUtc, IReadOnlyList<SkySample> samples, SiteLocation site) {
            if (samples.Count < MinSamplesPerHour || samples[^1].Utc - samples[0].Utc < MinCoveragePerHour) {
                return null;
            }
            if (samples.Any(s => !double.IsNaN(s.RainRate) && s.RainRate > 0d)) {
                return null;
            }
            var observer = new ObserverInfo { Latitude = site.Latitude, Longitude = site.Longitude, Elevation = site.Elevation };
            return new SkyHistoryRecord {
                HourStartUtc = hourUtc,
                Latitude = site.Latitude,
                Longitude = site.Longitude,
                SunAltitude = Math.Round(AstroUtil.GetSunAltitude(hourUtc.AddMinutes(30).ToLocalTime(), observer), 1),
                Sky = LiveSkyMonitor.Median(samples.Select(s => s.Sky)),
                Ambient = LiveSkyMonitor.Median(samples.Select(s => s.Ambient)),
                Humidity = LiveSkyMonitor.Median(samples.Select(s => s.Humidity)),
                SampleCount = samples.Count
            };
        }

        public async Task LabelPending(CancellationToken token, bool force = false) {
            var now = DateTime.UtcNow;
            if (!force && now - lastLabelUtc < LabelInterval) {
                return;
            }
            lastLabelUtc = now;

            var currentStore = store;
            var pending = currentStore.Snapshot().Where(r => !r.LabelResolved && r.HourStartUtc.AddHours(1) <= now).ToList();
            if (pending.Count == 0) {
                return;
            }

            var changed = false;
            foreach (var group in pending.GroupBy(r => (Math.Round(r.Latitude, 2), Math.Round(r.Longitude, 2)))) {
                var tooOld = group.Where(r => now - r.HourStartUtc > TimeSpan.FromDays(OpenMeteoClient.MaxPastDays)).ToList();
                var labelable = group.Except(tooOld).ToList();
                IReadOnlyList<ForecastHour> hours = Array.Empty<ForecastHour>();
                var model = ForecastModels.Resolve(settings.ForecastModelId, settings.Site);
                var modelId = model.Id;
                if (labelable.Count > 0) {
                    var pastDays = (int)Math.Ceiling((now - labelable.Min(r => r.HourStartUtc)).TotalDays) + 1;
                    try {
                        hours = await forecastService.FetchPast(model, labelable[0].Latitude, labelable[0].Longitude, pastDays, token);
                    } catch (OperationCanceledException) when (token.IsCancellationRequested) {
                        throw;
                    } catch (Exception ex) {
                        Logger.Warning($"Clear-O-Meter: labelling sky history failed: {ex.Message}");
                        continue;
                    }
                }

                currentStore.Update(records => {
                    foreach (var record in records.Where(r => group.Any(g => g.HourStartUtc == r.HourStartUtc))) {
                        if (tooOld.Any(t => t.HourStartUtc == record.HourStartUtc)) {
                            record.LabelResolved = true;
                            changed = true;
                            continue;
                        }
                        var slot = hours.FirstOrDefault(h => h.StartUtc == record.HourStartUtc);
                        if (slot != null && (slot.CloudCover.HasValue || slot.HasLayers)) {
                            record.Model = modelId;
                            record.CloudTotal = slot.CloudCover;
                            record.CloudLow = slot.CloudCoverLow;
                            record.CloudMid = slot.CloudCoverMid;
                            record.CloudHigh = slot.CloudCoverHigh;
                            record.ModelCloudCover = null;
                            record.LabelResolved = true;
                            changed = true;
                        } else if (now - record.HourStartUtc > GiveUpNullLabelAfter) {
                            record.LabelResolved = true;
                            changed = true;
                        }
                    }
                });
            }
            if (changed) {
                HistoryChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        private static DateTime TruncateToHour(DateTime utc) {
            return new DateTime(utc.Year, utc.Month, utc.Day, utc.Hour, 0, 0, DateTimeKind.Utc);
        }
    }
}
