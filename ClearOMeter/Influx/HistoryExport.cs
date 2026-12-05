using NINA.Plugin.ClearOMeter.Sky;
using System;
using System.Collections.Generic;
using System.Linq;

namespace NINA.Plugin.ClearOMeter.Influx {

    public sealed class HourExport {
        private readonly object gate = new object();
        private readonly Dictionary<DateTime, int> written = new Dictionary<DateTime, int>();
        private object source;

        public IReadOnlyList<string> Next(object store, IReadOnlyList<SkyHistoryRecord> records, string profileName, string hostName) {
            var lines = new List<string>();
            lock (gate) {
                var fresh = !ReferenceEquals(store, source);
                if (fresh) {
                    written.Clear();
                    source = store;
                }
                foreach (var record in records) {
                    var line = InfluxPoints.Hour(record, profileName, hostName);
                    var hash = line.GetHashCode();
                    if (written.TryGetValue(record.HourStartUtc, out var previous) && previous == hash) {
                        continue;
                    }
                    written[record.HourStartUtc] = hash;
                    if (!fresh) {
                        lines.Add(line);
                    }
                }
            }
            return lines;
        }

        public void Forget(IReadOnlyList<string> unwritten) {
            var hashes = unwritten
                .Where(line => line.StartsWith(InfluxPoints.HourMeasurement + ",", StringComparison.Ordinal))
                .Select(line => line.GetHashCode())
                .ToHashSet();
            lock (gate) {
                foreach (var hour in written.Where(entry => hashes.Contains(entry.Value)).Select(entry => entry.Key).ToList()) {
                    written.Remove(hour);
                }
            }
        }
    }

    public sealed class CalibrationExport {
        private readonly object gate = new object();
        private string lastSignature;

        public string Next(SkyCalibrationResult calibration, SkyCalibrationQuality quality, string profileName, string hostName, DateTime utc) {
            var line = InfluxPoints.Calibration(calibration, quality, profileName, hostName, utc);
            if (line == null) {
                return null;
            }
            var signature = line.Substring(0, line.LastIndexOf(' '));
            lock (gate) {
                if (signature == lastSignature) {
                    return null;
                }
                lastSignature = signature;
            }
            return line;
        }

        public void Forget(IReadOnlyList<string> unwritten) {
            if (unwritten.Any(line => line.StartsWith(InfluxPoints.CalibrationMeasurement + ",", StringComparison.Ordinal))) {
                lock (gate) {
                    lastSignature = null;
                }
            }
        }
    }
}
