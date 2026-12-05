using NINA.Astrometry;
using NINA.Core.MyMessageBox;
using NINA.Core.Utility;
using NINA.Equipment.Interfaces.Mediator;
using NINA.Plugin.ClearOMeter.Settings;
using NINA.Plugin.ClearOMeter.Forecast;
using NINA.Plugin.ClearOMeter.Influx;
using NINA.Plugin.ClearOMeter.Notifications;
using NINA.Plugin.ClearOMeter.Sky;
using NINA.Plugin.Interfaces;
using NINA.Profile.Interfaces;
using OxyPlot;
using OxyPlot.Axes;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.Composition;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace NINA.Plugin.ClearOMeter {

    [Export(typeof(IPluginManifest))]
    public class ClearOMeterPlugin : PluginBase, INotifyPropertyChanged {
        private readonly ClearOMeterRuntime runtime;

        private readonly IProfileService profileService;
        private readonly IWeatherDataMediator weatherDataMediator;

        [ImportingConstructor]
        public ClearOMeterPlugin(IProfileService profileService, IWeatherDataMediator weatherDataMediator) {
            this.profileService = profileService;
            this.weatherDataMediator = weatherDataMediator;
            runtime = ClearOMeterRuntime.Get(profileService, weatherDataMediator);
            runtime.SkyState.PropertyChanged += SkyState_PropertyChanged;
            runtime.Settings.PropertyChanged += Settings_PropertyChanged;
            runtime.Forecast.FetchingChanged += Forecast_FetchingChanged;
            runtime.Influx.StatusChanged += Influx_StatusChanged;

            RefreshCommand = new GalaSoft.MvvmLight.Command.RelayCommand(async () => await Refresh());
            RecalibrateCommand = new GalaSoft.MvvmLight.Command.RelayCommand(async () => await Recalibrate());
            ResetHistoryCommand = new GalaSoft.MvvmLight.Command.RelayCommand(ResetHistory);
            SendTestNotificationCommand = new GalaSoft.MvvmLight.Command.RelayCommand(async () => await SendTestNotification());
            TestInfluxCommand = new GalaSoft.MvvmLight.Command.RelayCommand(async () => await TestInflux());
            ExportInfluxHistoryCommand = new GalaSoft.MvvmLight.Command.RelayCommand(async () => await ExportInfluxHistory());
        }

        public override Task Teardown() {
            runtime.SkyState.PropertyChanged -= SkyState_PropertyChanged;
            runtime.Settings.PropertyChanged -= Settings_PropertyChanged;
            runtime.Forecast.FetchingChanged -= Forecast_FetchingChanged;
            runtime.Influx.StatusChanged -= Influx_StatusChanged;
            ClearOMeterRuntime.Shutdown();
            return base.Teardown();
        }

        public ClearOMeterSettings Settings => runtime.Settings;

        public IReadOnlyList<ForecastModel> ForecastModels => Forecast.ForecastModels.All;

        public string ForecastModelText {
            get {
                var model = runtime.ActiveModel;
                var how = Settings.ForecastModelId == ForecastModel.AutoId ? "automatic" : "manual";
                var precip = model.SupportsPrecipitationProbability ? "" : " - this model serves no precipitation probability, so that threshold is not applied";
                return $"{model.DisplayName} [{model.Id}], {how}{precip}";
            }
        }

        public Array TwilightDefinitions => Enum.GetValues(typeof(TwilightDefinition));
        public Array LiveSources => Enum.GetValues(typeof(LiveSkySource));
        public IReadOnlyList<CloudMetricOption> CloudMetrics { get; } = CloudMetricOption.All;

        public const int ChartPastHours = 6;

        // Every period the API itself can serve. What a given model returns is shown by the chart, not by this list.
        public IReadOnlyList<ForecastPeriod> ForecastPeriods { get; } = BuildForecastPeriods();

        public static IReadOnlyList<ForecastPeriod> BuildForecastPeriods() {
            var periods = new List<ForecastPeriod>();
            for (var days = 1; days <= OpenMeteoClient.MaxForecastDays; days++) {
                periods.Add(new ForecastPeriod(days, days == 1 ? "1 day" : $"{days} days"));
            }
            return periods;
        }

        private PlotModel forecastPlotModel;

        public PlotModel ForecastPlotModel {
            get => forecastPlotModel;
            private set {
                forecastPlotModel = value;
                RaisePropertyChanged();
            }
        }

        private PlotModel calibrationPlotModel;

        public PlotModel CalibrationPlotModel {
            get => calibrationPlotModel;
            private set {
                calibrationPlotModel = value;
                RaisePropertyChanged();
            }
        }

        // The sky-temperature rows only apply to that live source; with device cloud cover the live value is already
        // a percentage and is classified with the clear/overcast percentages from the forecast section.
        public Visibility SkyTemperatureVisibility => Settings.LiveSource == LiveSkySource.SkyTemperature ? Visibility.Visible : Visibility.Collapsed;

        public Visibility CloudCoverNoteVisibility => Settings.LiveSource == LiveSkySource.CloudCover ? Visibility.Visible : Visibility.Collapsed;

        public Visibility DiagnosticsVisibility =>
#if DEBUG
            Visibility.Visible;
#else
            Visibility.Collapsed;
#endif

        // Shown while a request is in flight: switching model discards the cache and refetches, which takes a moment.
        public Visibility FetchingVisibility => runtime.Forecast.IsFetching ? Visibility.Visible : Visibility.Collapsed;

        private void Forecast_FetchingChanged(object sender, EventArgs e) {
            var app = Application.Current;
            if (app?.Dispatcher != null && !app.Dispatcher.CheckAccess()) {
                app.Dispatcher.BeginInvoke((Action)(() => RaisePropertyChanged(nameof(FetchingVisibility))));
            } else {
                RaisePropertyChanged(nameof(FetchingVisibility));
            }
        }

        private void RebuildChart() {
            Rebuild("forecast chart", () => runtime.BuildForecastChart(ChartPastHours, Settings.ChartForecastDays * 24),
                model => ForecastPlotModel = model);
            Rebuild("calibration chart", () => runtime.BuildCalibrationScatter(), model => CalibrationPlotModel = model);
        }

        private void Rebuild(string what, Func<PlotModel> build, Action<PlotModel> publish) {
            try {
                var model = build();

                // Building the model is thread-safe, publishing it to the view is not worth risking: hand it over on
                // the dispatcher when the rebuild came from the background evaluation loop.
                var app = Application.Current;
                if (app?.Dispatcher != null && !app.Dispatcher.CheckAccess()) {
                    app.Dispatcher.BeginInvoke((Action)(() => publish(model)));
                } else {
                    publish(model);
                }
            } catch (Exception ex) {
                Logger.Error($"Clear-O-Meter: building the {what} failed", ex);
            }
        }

        public ICommand RefreshCommand { get; }
        public ICommand RecalibrateCommand { get; }
        public ICommand ResetHistoryCommand { get; }
        public ICommand SendTestNotificationCommand { get; }

        public string NotificationStatus => runtime.Notifier.Status;

        // The same line the Notify Conditions instruction would send right now.
        public string NotificationPreview {
            get {
                try {
                    return new Sequencer.NotifyConditions(profileService, weatherDataMediator).Compose();
                } catch (Exception ex) {
                    return $"Preview unavailable: {ex.Message}";
                }
            }
        }

        private async Task SendTestNotification() {
            var channels = new List<NotificationChannel>();
            if (Settings.NotifyDiscord) { channels.Add(NotificationChannel.Discord); }
            if (!Settings.NotificationsEnabled || channels.Count == 0) {
                MyMessageBox.Show("Enable notifications and at least one service first.", "Clear-O-Meter", MessageBoxButton.OK, MessageBoxResult.OK);
                return;
            }
            var message = NotificationPreview;
            var failures = new List<string>();
            foreach (var channel in channels) {
                var result = await runtime.Notifier.Send(channel, message, CancellationToken.None);
                if (!result.Sent) {
                    failures.Add($"{channel}: {result.Error}");
                }
            }
            MyMessageBox.Show(failures.Count == 0 ? "Sent." : string.Join(Environment.NewLine, failures), "Clear-O-Meter", MessageBoxButton.OK, MessageBoxResult.OK);
            RaiseStatusChanged();
        }

        public ICommand TestInfluxCommand { get; }

        public string InfluxStatus {
            get {
                if (!Settings.InfluxEnabled) {
                    return "Off";
                }
                if (InfluxConnection.From(Settings) == null) {
                    return "Needs an http(s) URL and a bucket";
                }
                return runtime.Influx.Status;
            }
        }

        private async Task TestInflux() {
            if (InfluxConnection.From(Settings) == null) {
                MyMessageBox.Show("Enable InfluxDB output and set its URL and bucket first.", "Clear-O-Meter", MessageBoxButton.OK, MessageBoxResult.OK);
                return;
            }
            var measurement = Settings.InfluxEventsMeasurement;
            var line = InfluxPoints.Connected(measurement, Settings.ProfileName, Environment.MachineName, DateTime.UtcNow);
            var result = await runtime.Influx.WriteNow(new[] { line }, CancellationToken.None);
            MyMessageBox.Show(result.Ok
                    ? $"Written: a \"Clear-O-Meter connected\" annotation in '{measurement}'."
                    : $"Not written - {result.Error}",
                "Clear-O-Meter", MessageBoxButton.OK, MessageBoxResult.OK);
            RaisePropertyChanged(nameof(InfluxStatus));
        }

        public ICommand ExportInfluxHistoryCommand { get; }

        private async Task ExportInfluxHistory() {
            if (InfluxConnection.From(Settings) == null) {
                MyMessageBox.Show("Enable InfluxDB output and set its URL and bucket first.", "Clear-O-Meter", MessageBoxButton.OK, MessageBoxResult.OK);
                return;
            }
            var (hours, result) = await runtime.InfluxExporter.ExportHistory(CancellationToken.None);
            MyMessageBox.Show(result.Ok
                    ? string.Format(CultureInfo.InvariantCulture, "Written: {0} recorded hours and the current calibration.", hours)
                    : $"Stopped - {result.Error}",
                "Clear-O-Meter", MessageBoxButton.OK, MessageBoxResult.OK);
            RaisePropertyChanged(nameof(InfluxStatus));
        }

        private void Influx_StatusChanged(object sender, EventArgs e) {
            RaisePropertyChanged(nameof(InfluxStatus));
        }

        public string SiteText {
            get {
                var site = Settings.Site;
                return string.Format(CultureInfo.InvariantCulture, "{0:0.0000}°, {1:0.0000}°, {2:0} m ({3})", site.Latitude, site.Longitude, site.Elevation, site.IsManual ? "manual" : "profile");
            }
        }

        public string DarkTimeText {
            get {
                try {
                    var dark = runtime.CurrentDarkTime();
                    if (dark.Window == null) {
                        return "No dark window within the next nights";
                    }
                    return dark.IsDark
                        ? $"Dark now until {dark.Window.End:HH:mm} ({dark.Remaining.TotalHours:0.0}h remaining)"
                        : $"Next dark window {dark.Window.Start:ddd HH:mm} - {dark.Window.End:ddd HH:mm} ({dark.Window.Duration.TotalHours:0.0}h)";
                } catch (Exception ex) {
                    return $"Dark time calculation failed: {ex.Message}";
                }
            }
        }

        public string ForecastText {
            get {
                var snapshot = runtime.Forecast.Latest;
                if (snapshot == null) {
                    return "Not fetched yet";
                }
                if (!snapshot.IsValid) {
                    return $"Fetch failed at {snapshot.FetchedUtc.ToLocalTime():HH:mm}: {snapshot.Error}";
                }
                var now = snapshot.HourAt(DateTime.UtcNow);
                var thresholds = runtime.Thresholds;
                var current = now == null ? "n/a" : $"cloud {ForecastEvaluator.EffectiveCloud(now, thresholds.Metric)?.ToString("0") ?? "n/a"}%, precip {now.PrecipitationProbability?.ToString("0") ?? "n/a"}%";
                return $"Fetched {snapshot.FetchedUtc.ToLocalTime():HH:mm}, until {snapshot.CoverageEndUtc.ToLocalTime():ddd HH:mm}. This hour: {current} ({ForecastEvaluator.Classify(now, thresholds)})";
            }
        }

        // The same sky temperature · cover · state line the Loop While blocks show.
        public string SkyStateHeadline => runtime.SkyState.LiveSummary;

        public string MappingText {
            get {
                var mapping = runtime.SkyState.MappingDescription;
                if (Settings.LiveSource != LiveSkySource.SkyTemperature) {
                    return $"{mapping} (calibration applies to the Sky temperature source; history is recorded either way)";
                }
                var calibration = runtime.SkyState.Calibration;
                return Settings.UseSkyCalibration && calibration != null && !calibration.IsValid
                    ? $"{mapping}. Calibration not in use: {calibration.Status}"
                    : mapping;
            }
        }

        public string HistoryText {
            get {
                var records = runtime.Recorder.Store.Snapshot();
                var labelled = records.Count(r => r.CloudFor(Settings.CloudMetric).HasValue);
                var calibration = runtime.SkyState.Calibration;
                return $"{records.Count} hours recorded, {labelled} labelled. {calibration?.Description}";
            }
        }

        // How trustworthy the calibration is, measured against history it was not fitted on.
        public string QualityHeadline => runtime.SkyState.CalibrationQuality?.Headline ?? "Not checked yet";

        public string QualityDetail => runtime.SkyState.CalibrationQuality?.Detail ?? string.Empty;

        // Says why history is or is not accumulating: an hour is only stored when the device is connected and the hour
        // gathered enough samples before it ended. Daytime hours are stored too; the calibration fits them apart from
        // the nights, with the other hours at a similar sun altitude.
        public string RecordingText {
            get {
                try {
                    if (!runtime.LiveSky.Connected) {
                        return "Not recording: weather device not connected";
                    }
                    var site = Settings.Site;
                    var sunAltitude = AstroUtil.GetSunAltitude(DateTime.Now, new ObserverInfo { Latitude = site.Latitude, Longitude = site.Longitude, Elevation = site.Elevation });
                    var daytime = sunAltitude >= SkyHistoryRecorder.MaxSunAltitude
                        ? string.Format(CultureInfo.InvariantCulture,
                            ". Daytime hour (sun at {0:0.0}°): calibrated with the other hours at a similar sun altitude", sunAltitude)
                        : string.Empty;
                    return string.Format(CultureInfo.InvariantCulture,
                        "Recording: {0} samples in the current hour (needs {1} over {2:0} min, stored when the hour ends){3}",
                        runtime.Recorder.SamplesThisHour, SkyHistoryRecorder.MinSamplesPerHour, SkyHistoryRecorder.MinCoveragePerHour.TotalMinutes, daytime);
                } catch (Exception ex) {
                    return $"Recording status unavailable: {ex.Message}";
                }
            }
        }

        private async Task Refresh() {
            try {
                await runtime.SkyState.Evaluate(CancellationToken.None);
            } catch (Exception ex) {
                Logger.Error("Clear-O-Meter: refresh failed", ex);
            }
            RaiseStatusChanged();
        }

        private async Task Recalibrate() {
            try {
                await runtime.Recorder.LabelPending(CancellationToken.None, force: true);
                runtime.SkyState.RecomputeCalibration();
            } catch (Exception ex) {
                Logger.Error("Clear-O-Meter: recalibration failed", ex);
            }
            RaiseStatusChanged();
        }

        private void ResetHistory() {
            var answer = MyMessageBox.Show("Delete all recorded sky history for this profile? The calibration will be lost.", "Clear-O-Meter", MessageBoxButton.YesNo, MessageBoxResult.No);
            if (answer != MessageBoxResult.Yes) {
                return;
            }
            runtime.Recorder.Reset();
            RaiseStatusChanged();
        }

        private void SkyState_PropertyChanged(object sender, PropertyChangedEventArgs e) {
            RaiseStatusChanged();
        }

        private void Settings_PropertyChanged(object sender, PropertyChangedEventArgs e) {
            RaisePropertyChanged(nameof(SiteText));
            RaisePropertyChanged(nameof(DarkTimeText));
            RaisePropertyChanged(nameof(MappingText));
            RaisePropertyChanged(nameof(ForecastModelText));
            RaisePropertyChanged(nameof(SkyTemperatureVisibility));
            RaisePropertyChanged(nameof(CloudCoverNoteVisibility));
            RaisePropertyChanged(nameof(NotificationPreview));
            RaisePropertyChanged(nameof(NotificationStatus));
            RaisePropertyChanged(nameof(InfluxStatus));

            // Thresholds, metric, site and twilight all change what the chart draws, so redraw it now rather than
            // leaving the page showing the previous settings until the next evaluation tick.
            RebuildChart();
        }

        private void RaiseStatusChanged() {
            RebuildChart();
            RaisePropertyChanged(nameof(ForecastText));
            RaisePropertyChanged(nameof(ForecastModelText));
            RaisePropertyChanged(nameof(SkyStateHeadline));
            RaisePropertyChanged(nameof(MappingText));
            RaisePropertyChanged(nameof(HistoryText));
            RaisePropertyChanged(nameof(RecordingText));
            RaisePropertyChanged(nameof(QualityHeadline));
            RaisePropertyChanged(nameof(NotificationStatus));
            RaisePropertyChanged(nameof(NotificationPreview));
            RaisePropertyChanged(nameof(QualityDetail));
            RaisePropertyChanged(nameof(DarkTimeText));
        }

        public event PropertyChangedEventHandler PropertyChanged;

        protected void RaisePropertyChanged([CallerMemberName] string propertyName = null) {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }
}
