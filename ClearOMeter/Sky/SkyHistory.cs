using NINA.Plugin.ClearOMeter.Forecast;
using NINA.Plugin.ClearOMeter.Settings;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace NINA.Plugin.ClearOMeter.Sky {

    public sealed class SkyHistoryRecord {
        public DateTime HourStartUtc { get; init; }
        public double Latitude { get; init; }
        public double Longitude { get; init; }
        public double Sky { get; init; } = double.NaN;
        public double Ambient { get; init; } = double.NaN;
        public double Humidity { get; init; } = double.NaN;
        public int SampleCount { get; init; }

        // Sun altitude at the middle of the hour. NaN for rows recorded before it was stored, which were all taken
        // below -6 degrees, so NaN reads as night.
        public double SunAltitude { get; init; } = double.NaN;

        // What the model said for the hour, every layer of it, so any metric can be applied to it later.
        public string Model { get; set; }
        public double? CloudTotal { get; set; }
        public double? CloudLow { get; set; }
        public double? CloudMid { get; set; }
        public double? CloudHigh { get; set; }

        // The number the calibration anchors on: the configured metric applied to the layers above. Rows written
        // before the layers were kept carry only this, in whatever metric was configured at the time.
        public double? ModelCloudCover { get; set; }
        public bool LabelResolved { get; set; }

        public bool IsNight => double.IsNaN(SunAltitude) || SunAltitude < SkyHistoryRecorder.MaxSunAltitude;

        public bool HasModelCloud => CloudTotal.HasValue || CloudLow.HasValue || CloudMid.HasValue || CloudHigh.HasValue;

        public double? CloudFor(CloudCoverMetric metric) {
            return HasModelCloud
                ? ForecastEvaluator.EffectiveCloud(new ForecastHour(HourStartUtc, CloudTotal, null, CloudLow, CloudMid, CloudHigh), metric)
                : ModelCloudCover;
        }

        public SkyHistoryRecord WithMetric(CloudCoverMetric metric) {
            var copy = (SkyHistoryRecord)MemberwiseClone();
            copy.ModelCloudCover = CloudFor(metric);
            return copy;
        }
    }

    public static class SkyHistorySelection {

        // What the calibration is fitted on: every recorded hour, day and night.
        //
        // There used to be a filter here that looked for the temperature at which the sensor's own correction gives
        // way - where a clear sky starts reading warmer as the air warms - and dropped everything above it. On nine
        // days of one September that looked sound. On three years it is wrong: across seasons a clear sky really is
        // warmer when the air is warmer (about -25 degC on a winter night, -12 on a summer one), so the test fired
        // at -2 degC and threw away 17,997 hours of 18,126. The relation it was looking for and ordinary seasonal
        // physics are the same shape, and this cannot tell them apart. A sensor whose K factors genuinely give out
        // is a problem to fix at the sensor, or to see in the recorded hours, not to guess at here.
        public static IReadOnlyList<SkyHistoryRecord> ForCalibration(IEnumerable<SkyHistoryRecord> records, CloudCoverMetric metric) {
            return records.Select(r => r.WithMetric(metric)).ToList();
        }
    }

    // Hourly aggregates of the live sky readings, captured at runtime only, persisted per NINA profile as CSV.
    public sealed class SkyHistoryStore {
        public const int MaxRecords = 20000;
        private const string Header = "hour_start_utc,latitude,longitude,sky,ambient,humidity,samples,sun_altitude,model,cloud_total,cloud_low,cloud_mid,cloud_high,label_resolved";
        private const int Columns = 14;
        private const int LegacyColumns = 9;

        private readonly object lockObj = new object();
        private List<SkyHistoryRecord> records = new List<SkyHistoryRecord>();

        public SkyHistoryStore(string filePath) {
            FilePath = filePath;
            Load();
        }

        public string FilePath { get; }

        public IReadOnlyList<SkyHistoryRecord> Snapshot() {
            lock (lockObj) {
                return records.ToList();
            }
        }

        public void Add(SkyHistoryRecord record) {
            lock (lockObj) {
                records.RemoveAll(r => r.HourStartUtc == record.HourStartUtc);
                records.Add(record);
                records.Sort((a, b) => a.HourStartUtc.CompareTo(b.HourStartUtc));
                if (records.Count > MaxRecords) {
                    records.RemoveRange(0, records.Count - MaxRecords);
                }
                Save();
            }
        }

        public void Update(Action<IReadOnlyList<SkyHistoryRecord>> mutate) {
            lock (lockObj) {
                mutate(records);
                Save();
            }
        }

        public void Clear() {
            lock (lockObj) {
                records.Clear();
                Save();
            }
        }

        private void Load() {
            lock (lockObj) {
                records = new List<SkyHistoryRecord>();
                if (!File.Exists(FilePath)) {
                    return;
                }
                foreach (var line in File.ReadLines(FilePath).Skip(1)) {
                    var record = ParseLine(line);
                    if (record != null) {
                        records.Add(record);
                    }
                }
                records.Sort((a, b) => a.HourStartUtc.CompareTo(b.HourStartUtc));
            }
        }

        private void Save() {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
            var tmp = FilePath + ".tmp";
            using (var writer = new StreamWriter(tmp, false)) {
                writer.WriteLine(Header);
                foreach (var r in records) {
                    writer.WriteLine(FormatLine(r));
                }
            }
            File.Move(tmp, FilePath, true);
        }

        public static string FormatLine(SkyHistoryRecord r) {
            var c = CultureInfo.InvariantCulture;
            return string.Join(",",
                r.HourStartUtc.ToString("yyyy-MM-ddTHH:mm:ssZ", c),
                r.Latitude.ToString("R", c),
                r.Longitude.ToString("R", c),
                r.Sky.ToString("R", c),
                r.Ambient.ToString("R", c),
                r.Humidity.ToString("R", c),
                r.SampleCount.ToString(c),
                r.SunAltitude.ToString("0.#", c),
                r.Model ?? "",
                Optional(r.CloudTotal),
                Optional(r.CloudLow),
                Optional(r.CloudMid),
                Optional(r.CloudHigh),
                r.LabelResolved ? "1" : "0");
        }

        private static string Optional(double? value) => value?.ToString("R", CultureInfo.InvariantCulture) ?? "";

        private static double? Optional(string text) => string.IsNullOrEmpty(text) ? null : double.Parse(text, CultureInfo.InvariantCulture);

        public static SkyHistoryRecord ParseLine(string line) {
            var parts = line.Split(',');
            if (parts.Length != Columns && parts.Length != LegacyColumns) {
                return null;
            }
            var c = CultureInfo.InvariantCulture;
            if (!DateTime.TryParse(parts[0], c, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var hour)) {
                return null;
            }
            if (parts.Length == Columns) {
                var record = new SkyHistoryRecord {
                    HourStartUtc = DateTime.SpecifyKind(hour, DateTimeKind.Utc),
                    Latitude = double.Parse(parts[1], c),
                    Longitude = double.Parse(parts[2], c),
                    Sky = double.Parse(parts[3], c),
                    Ambient = double.Parse(parts[4], c),
                    Humidity = double.Parse(parts[5], c),
                    SampleCount = int.Parse(parts[6], c),
                    SunAltitude = double.Parse(parts[7], c),
                    Model = string.IsNullOrEmpty(parts[8]) ? null : parts[8],
                    CloudTotal = Optional(parts[9]),
                    CloudLow = Optional(parts[10]),
                    CloudMid = Optional(parts[11]),
                    CloudHigh = Optional(parts[12]),
                    LabelResolved = parts[13] == "1"
                };
                return record;
            }
            // A row from before the layers were kept: its single label is in an unknown metric, so it is kept only
            // as a fallback and the row is queued to be labelled again with every layer.
            return new SkyHistoryRecord {
                HourStartUtc = DateTime.SpecifyKind(hour, DateTimeKind.Utc),
                Latitude = double.Parse(parts[1], c),
                Longitude = double.Parse(parts[2], c),
                Sky = double.Parse(parts[3], c),
                Ambient = double.Parse(parts[4], c),
                Humidity = double.Parse(parts[5], c),
                SampleCount = int.Parse(parts[6], c),
                ModelCloudCover = Optional(parts[7]),
                LabelResolved = false
            };
        }
    }
}
