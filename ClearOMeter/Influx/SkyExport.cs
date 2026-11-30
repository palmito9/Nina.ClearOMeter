using NINA.Plugin.ClearOMeter.Settings;
using NINA.Plugin.ClearOMeter.Sky;
using System;
using System.Collections.Generic;

namespace NINA.Plugin.ClearOMeter.Influx {

    public sealed class SkyExport {
        private readonly object gate = new object();
        private DateTime lastWrittenUtc = DateTime.MinValue;
        private DateTime? clearSinceUtc;

        public IReadOnlyList<string> Next(SkyEvaluation evaluation, TimeSpan interval, string source,
                string eventsMeasurement, string profileName, string hostName) {
            var lines = new List<string>();
            lock (gate) {
                var changed = evaluation.Previous != evaluation.State;
                if (changed || evaluation.Utc - lastWrittenUtc >= interval) {
                    lines.Add(InfluxPoints.Sky(evaluation, source, profileName, hostName));
                    lastWrittenUtc = evaluation.Utc;
                }
                if (!changed) {
                    return lines;
                }

                lines.Add(InfluxPoints.SkyStateChanged(eventsMeasurement, evaluation, profileName, hostName));
                if (evaluation.Previous == SkyState.Clear && clearSinceUtc.HasValue) {
                    lines.Add(InfluxPoints.ClearPeriod(eventsMeasurement, clearSinceUtc.Value, evaluation.Utc, profileName, hostName));
                    clearSinceUtc = null;
                }
                if (evaluation.State == SkyState.Clear) {
                    clearSinceUtc = evaluation.Utc;
                }
            }
            return lines;
        }
    }
}
