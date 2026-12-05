using NINA.Core.Utility;
using NINA.Plugin.ClearOMeter.Forecast;
using NINA.Plugin.ClearOMeter.Settings;
using NINA.Plugin.ClearOMeter.Sky;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;

namespace NINA.Plugin.ClearOMeter.Influx {

    public sealed class InfluxExporter : IDisposable {
        public const int MinimumLiveIntervalSeconds = 10;

        private readonly ClearOMeterSettings settings;
        private readonly ForecastService forecast;
        private readonly SkyStateService skyState;
        private readonly SkyHistoryRecorder recorder;
        private readonly InfluxWriter writer;
        private readonly ForecastExport forecastExport = new ForecastExport();
        private readonly SkyExport skyExport = new SkyExport();
        private readonly HourExport hourExport = new HourExport();
        private readonly CalibrationExport calibrationExport = new CalibrationExport();

        public InfluxExporter(ClearOMeterSettings settings, ForecastService forecast, SkyStateService skyState,
                SkyHistoryRecorder recorder, InfluxWriter writer) {
            this.settings = settings;
            this.forecast = forecast;
            this.skyState = skyState;
            this.recorder = recorder;
            this.writer = writer;
            forecast.Updated += Forecast_Updated;
            skyState.Evaluated += SkyState_Evaluated;
            skyState.PropertyChanged += SkyState_PropertyChanged;
            recorder.HistoryChanged += Recorder_HistoryChanged;
            settings.PropertyChanged += Settings_PropertyChanged;
            writer.Discarded += Writer_Discarded;
            ExportForecast(forecast.Latest);
            ExportCalibration();
            _ = Task.Run(SeedHours);
        }

        public async Task<(int Hours, InfluxWriteResult Result)> ExportHistory(CancellationToken token) {
            var profile = settings.ProfileName;
            var host = Environment.MachineName;
            var records = recorder.Store.Snapshot();
            var lines = new List<string>(records.Count + 1);
            foreach (var record in records) {
                lines.Add(InfluxPoints.Hour(record, profile, host));
            }
            var calibration = InfluxPoints.Calibration(skyState.Calibration, skyState.CalibrationQuality, profile, host, DateTime.UtcNow);
            if (calibration != null) {
                lines.Add(calibration);
            }
            var result = await writer.WriteNow(lines, token);
            return (records.Count, result);
        }

        private void SkyState_Evaluated(object sender, SkyEvaluation evaluation) {
            try {
                var interval = TimeSpan.FromSeconds(Math.Max(MinimumLiveIntervalSeconds, settings.InfluxLiveIntervalSeconds));
                var lines = skyExport.Next(evaluation, interval, settings.LiveSource.ToString(),
                    settings.InfluxEventsMeasurement, settings.ProfileName, Environment.MachineName);
                if (lines.Count > 0) {
                    writer.Enqueue(lines);
                }
            } catch (Exception ex) {
                Logger.Error("Clear-O-Meter: preparing the live sky for InfluxDB failed", ex);
            }
        }

        private void SkyState_PropertyChanged(object sender, PropertyChangedEventArgs e) {
            if (e.PropertyName == nameof(SkyStateService.Calibration)) {
                ExportCalibration();
            }
        }

        private void Recorder_HistoryChanged(object sender, EventArgs e) {
            _ = Task.Run(ExportHours);
        }

        private void Forecast_Updated(object sender, ForecastSnapshot snapshot) {
            ExportForecast(snapshot);
        }

        private void Writer_Discarded(object sender, IReadOnlyList<string> lines) {
            try {
                forecastExport.Forget(lines);
                hourExport.Forget(lines);
                calibrationExport.Forget(lines);
            } catch (Exception ex) {
                Logger.Error("Clear-O-Meter: noting what was not written to InfluxDB failed", ex);
            }
        }

        private void Settings_PropertyChanged(object sender, PropertyChangedEventArgs e) {
            ExportForecast(forecast.Latest);
            if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName.StartsWith("Influx", StringComparison.Ordinal)) {
                ExportCalibration();
                _ = Task.Run(ExportHours);
            }
        }

        private void ExportForecast(ForecastSnapshot snapshot) {
            try {
                var target = InfluxConnection.From(settings);
                if (target == null || snapshot == null || !snapshot.IsValid || !ForecastService.SameSite(snapshot, settings.Site)) {
                    return;
                }
                var model = ForecastModels.Resolve(snapshot.ModelId, settings.Site);
                var thresholds = ClearOMeterRuntime.ThresholdsFor(settings, model);
                writer.Enqueue(forecastExport.Next(snapshot, thresholds, settings.ProfileName, Environment.MachineName, target.WriteUrl));
            } catch (Exception ex) {
                Logger.Error("Clear-O-Meter: preparing the forecast for InfluxDB failed", ex);
            }
        }

        private void ExportCalibration() {
            try {
                if (InfluxConnection.From(settings) == null) {
                    return;
                }
                var line = calibrationExport.Next(skyState.Calibration, skyState.CalibrationQuality,
                    settings.ProfileName, Environment.MachineName, DateTime.UtcNow);
                if (line != null) {
                    writer.Enqueue(new[] { line });
                }
            } catch (Exception ex) {
                Logger.Error("Clear-O-Meter: preparing the calibration for InfluxDB failed", ex);
            }
        }

        private void SeedHours() {
            try {
                var store = recorder.Store;
                hourExport.Next(store, store.Snapshot(), settings.ProfileName, Environment.MachineName);
            } catch (Exception ex) {
                Logger.Error("Clear-O-Meter: reading the sky history for InfluxDB failed", ex);
            }
        }

        private void ExportHours() {
            try {
                if (InfluxConnection.From(settings) == null) {
                    return;
                }
                var store = recorder.Store;
                var lines = hourExport.Next(store, store.Snapshot(), settings.ProfileName, Environment.MachineName);
                if (lines.Count > 0) {
                    writer.Enqueue(lines);
                }
            } catch (Exception ex) {
                Logger.Error("Clear-O-Meter: preparing the sky history for InfluxDB failed", ex);
            }
        }

        public void Dispose() {
            forecast.Updated -= Forecast_Updated;
            skyState.Evaluated -= SkyState_Evaluated;
            skyState.PropertyChanged -= SkyState_PropertyChanged;
            recorder.HistoryChanged -= Recorder_HistoryChanged;
            settings.PropertyChanged -= Settings_PropertyChanged;
            writer.Discarded -= Writer_Discarded;
        }
    }
}
