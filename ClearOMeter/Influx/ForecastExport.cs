using NINA.Plugin.ClearOMeter.Forecast;
using System;
using System.Collections.Generic;
using System.Linq;

namespace NINA.Plugin.ClearOMeter.Influx {

    public sealed class ForecastExport {
        private readonly object gate = new object();
        private string lastSignature;

        public IReadOnlyList<string> Next(ForecastSnapshot snapshot, ForecastThresholds thresholds, string profileName, string hostName, string target) {
            if (snapshot == null || !snapshot.IsValid) {
                return Array.Empty<string>();
            }
            var signature = target + "\n" + string.Join("\n", InfluxPoints.Forecast(snapshot, thresholds, profileName, hostName, null));
            lock (gate) {
                if (signature == lastSignature) {
                    return Array.Empty<string>();
                }
                lastSignature = signature;
            }
            return InfluxPoints.Forecast(snapshot, thresholds, profileName, hostName, LineProtocol.UnixMilliseconds(snapshot.FetchedUtc));
        }

        public void Forget(IReadOnlyList<string> unwritten) {
            if (unwritten.Any(line => line.StartsWith(InfluxPoints.ForecastMeasurement + ",", StringComparison.Ordinal))) {
                lock (gate) {
                    lastSignature = null;
                }
            }
        }
    }
}
