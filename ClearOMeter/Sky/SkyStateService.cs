using NINA.Astrometry;
using NINA.Core.Utility;
using NINA.Plugin.ClearOMeter.Forecast;
using NINA.Plugin.ClearOMeter.Settings;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;

namespace NINA.Plugin.ClearOMeter.Sky {

    public sealed record SkyEvaluation(DateTime Utc, SkyState Previous, SkyState State, SkyState ForecastState,
        double LivePercent, double LiveExcess, double SkyTemperature, double Ambient, double Humidity, string Issue, string Reason);

    public class SkyStateService : BaseINPC, IDisposable {
        public static readonly TimeSpan EvaluationInterval = TimeSpan.FromSeconds(10);
        public static readonly TimeSpan NearTermHorizon = TimeSpan.FromHours(2);

        private readonly ClearOMeterSettings settings;
        private readonly ForecastService forecastService;
        private readonly LiveSkyMonitor liveSky;
        private readonly SkyHistoryRecorder recorder;
        private readonly SkyStateDebouncer debouncer;
        private readonly SemaphoreSlim evaluationGate = new SemaphoreSlim(1, 1);
        private readonly CancellationTokenSource loopCts = new CancellationTokenSource();
        private SkyCalibrationResult calibration;
        private SkyCalibrationQuality calibrationQuality;

        public SkyStateService(ClearOMeterSettings settings, ForecastService forecastService, LiveSkyMonitor liveSky, SkyHistoryRecorder recorder) {
            this.settings = settings;
            this.forecastService = forecastService;
            this.liveSky = liveSky;
            this.recorder = recorder;
            debouncer = new SkyStateDebouncer(settings.RequiredAgreement);
            RecomputeCalibration();
            recorder.HistoryChanged += (s, e) => RecomputeCalibration();
            settings.PropertyChanged += Settings_PropertyChanged;
            _ = Task.Run(() => Loop(loopCts.Token));
        }

        public SkyState State { get; private set; } = SkyState.Unknown;
        public string LastReason { get; private set; }
        public SkyState ForecastState { get; private set; } = SkyState.Unknown;
        public double LivePercent { get; private set; } = double.NaN;
        public double LiveExcess { get; private set; } = double.NaN;
        public double LiveSkyTemperature { get; private set; } = double.NaN;
        public double LiveAmbient { get; private set; } = double.NaN;

        // Kept beside the temperature: the calibration reads the sky against both.
        public double LiveHumidity { get; private set; } = double.NaN;
        public string LiveIssue { get; private set; }
        public DateTime LastEvaluationUtc { get; private set; } = DateTime.MinValue;

        public event EventHandler<SkyEvaluation> Evaluated;
        public SkyCalibrationResult Calibration => calibration;

        // Hold-out check of the current calibration; recomputed whenever the history or the fit changes.
        public SkyCalibrationQuality CalibrationQuality => calibrationQuality;

        public string MappingDescription {
            get {
                return settings.LiveSource switch {
                    LiveSkySource.None => "Forecast only",
                    LiveSkySource.CloudCover => "Device cloud cover",
                    _ => ActiveSkyMapping().Description
                };
            }
        }

        // The state on its own, so the options page can give it the single bold word on that line.
        public string StatusHeadline => State.ToString();

        public string StatusDetail {
            get {
                var live = LiveFigure(LivePercent, LiveExcess) ?? LiveIssue
                    ?? (State != SkyState.Unknown && !double.IsNaN(LiveSkyTemperature) ? null : "n/a");
                var measured = string.Empty;
                if (!double.IsNaN(LiveSkyTemperature)) {
                    measured = string.Format(CultureInfo.InvariantCulture, " [sky {0:0.0}°C, ambient {1:0.0}°C]", LiveSkyTemperature, LiveAmbient);
                }
                // The forecast is named as context, and named as context: it is on the chart beside this line and
                // worth a glance, but it decides nothing here and the wording should not suggest that it does.
                return live == null
                    ? $"live{measured} -> {State}. Forecast {ForecastState}, for reference."
                    : $"live {live}{measured} -> {State}. Forecast {ForecastState}, for reference.";
            }
        }

        public string StatusText => $"{StatusHeadline} - {StatusDetail}";

        // The three live numbers, in the order they are derived: what the sensor reads, what that maps to, and what
        // it means. Each is left out when there is nothing to say - a cloud-cover device reports no temperature -
        // so the state is always the last word and never the only one without reason.
        public string LiveSummary => SummariseLive(LiveSkyTemperature, LivePercent, LiveExcess, State);

        public static string SummariseLive(double skyTemperature, double percent, double excess, SkyState state) {
            var parts = new List<string>();
            if (!double.IsNaN(skyTemperature)) {
                parts.Add(skyTemperature.ToString("0.0", CultureInfo.InvariantCulture) + "°C");
            }
            var figure = LiveFigure(percent, excess);
            if (figure != null) {
                parts.Add(figure);
            }
            parts.Add(state.ToString());
            return string.Join(" · ", parts);
        }

        private static string LiveFigure(double percent, double excess) {
            if (!double.IsNaN(excess)) {
                var rounded = Math.Round(excess, 1, MidpointRounding.AwayFromZero);
                return Math.Abs(rounded).ToString("0.0", CultureInfo.InvariantCulture) + (rounded < 0d ? "° below clear" : "° above clear");
            }
            return double.IsNaN(percent) ? null : percent.ToString("0", CultureInfo.InvariantCulture) + "%";
        }

        // Returns the debounced state; evaluates synchronously first when no evaluation happened recently (e.g. right after startup).
        public SkyState GetState() {
            if (DateTime.UtcNow - LastEvaluationUtc > EvaluationInterval + EvaluationInterval) {
                Task.Run(() => Evaluate(CancellationToken.None)).GetAwaiter().GetResult();
            }
            return State;
        }

        public void RecomputeCalibration() {
            var history = SkyHistorySelection.ForCalibration(recorder.Store.Snapshot(), CalibrationChart.BaselineMetric);
            calibration = SkyCalibration.Fit(history, settings.MaxCloudCoverPercent, settings.OvercastCloudCoverPercent);
            calibrationQuality = SkyCalibrationQualityCheck.Evaluate(history, settings.MaxCloudCoverPercent, settings.OvercastCloudCoverPercent);
            RaisePropertyChanged(nameof(Calibration));
            RaisePropertyChanged(nameof(CalibrationQuality));
            RaisePropertyChanged(nameof(MappingDescription));
        }

        // Everything the fit is built from: where the two anchor classes are cut.
        public static bool AffectsCalibration(string propertyName) {
            return propertyName == nameof(ClearOMeterSettings.MaxCloudCoverPercent)
                || propertyName == nameof(ClearOMeterSettings.OvercastCloudCoverPercent);
        }

        public ISkyPercentMapping ActiveSkyMapping() {
            var c = calibration;
            if (settings.UseSkyCalibration && c != null && c.IsValid) {
                return c;
            }
            return new ManualSkyMapping(settings.ManualSkyClearAt, settings.ManualSkyOvercastAt);
        }

        public SkyContext CurrentContext() => ContextAt(DateTime.UtcNow, LiveAmbient, LiveHumidity);

        // Far enough ahead for the state, and never less than the charts are showing.
        private TimeSpan Horizon() {
            var charted = TimeSpan.FromDays(settings.ChartForecastDays);
            return charted > NearTermHorizon ? charted : NearTermHorizon;
        }

        // What the state was decided on, for the log and the block tooltips.
        private static string Reason(SkyState state, double livePercent, double liveExcess, double skyTemperature, string issue) {
            var figure = LiveFigure(livePercent, liveExcess);
            if (figure == null && state != SkyState.Unknown && !double.IsNaN(skyTemperature)) {
                figure = skyTemperature.ToString("0.0", CultureInfo.InvariantCulture) + "°C";
            }
            return figure == null ? issue ?? "no live reading" : $"live {figure} -> {state}";
        }

        public async Task Evaluate(CancellationToken token) {
            await evaluationGate.WaitAsync(token);
            try {
                var now = DateTime.UtcNow;
                var model = ForecastModels.Resolve(settings.ForecastModelId, settings.Site);
                var thresholds = ClearOMeterRuntime.ThresholdsFor(settings, model);
                // This runs every few seconds and is what keeps the shared snapshot fresh, so it asks for the
                // whole period the charts draw rather than just the hours the state needs. Asking for two hours
                // capped every chart in the plugin at the three days that is the fetch's own floor.
                var snapshot = await forecastService.Get(model, settings.Site, now + Horizon(), token);
                var forecast = ForecastEvaluator.NearTerm(snapshot, now, thresholds);

                var reading = liveSky.GetReading(now);
                LiveSkyTemperature = reading.Available ? reading.Sky : double.NaN;
                LiveAmbient = reading.Available ? reading.Ambient : double.NaN;
                LiveHumidity = reading.Available ? reading.Humidity : double.NaN;

                // The state is the live reading and nothing else: a device's cloud cover against the two percentages,
                // a sky temperature against how far it sits above a clear sky. The forecast is fetched here because
                // this loop is what keeps the shared snapshot fresh for the charts and the forecast gates - it has no
                // say in the state itself.
                var previous = State;
                var (live, livePercent, liveExcess, issue) = ComputeLive(reading, now, previous);

                debouncer.RequiredAgreement = settings.RequiredAgreement;
                State = debouncer.Push(live);
                LastReason = Reason(live, livePercent, liveExcess, LiveSkyTemperature, issue);
                ForecastState = forecast;
                LivePercent = livePercent;
                LiveExcess = liveExcess;
                LiveIssue = issue;
                LastEvaluationUtc = now;

                if (previous != State) {
                    Logger.Info($"Clear-O-Meter: sky state {previous} -> {State} ({LastReason})");
                }
                RaisePropertyChanged(string.Empty);
                Evaluated?.Invoke(this, new SkyEvaluation(now, previous, State, ForecastState,
                    LivePercent, LiveExcess, LiveSkyTemperature, LiveAmbient, LiveHumidity, LiveIssue, LastReason));
            } finally {
                evaluationGate.Release();
            }
        }

        // The live reading as cloud cover over time, using the mapping in force, for the chart's past window.
        // Same conversion as the current state, so the line and the state can never tell different stories.
        public IReadOnlyList<LivePoint> LiveHistory(TimeSpan window) {
            var source = settings.LiveSource;
            if (source == LiveSkySource.None) {
                return Array.Empty<LivePoint>();
            }
            var since = DateTime.UtcNow - window;
            var mapping = ActiveSkyMapping();
            var points = new List<LivePoint>();
            foreach (var sample in liveSky.Snapshot()) {
                if (sample.Utc < since) {
                    continue;
                }
                var percent = source == LiveSkySource.CloudCover
                    ? sample.CloudCover
                    : mapping.ToPercent(sample.Sky, ContextAt(sample.Utc, sample.Ambient, sample.Humidity));
                if (!double.IsNaN(percent)) {
                    points.Add(new LivePoint(sample.Utc, percent));
                }
            }
            return points;
        }

        // The raw sky temperature over the same window: what the chart shows when the source is sky temperature,
        // because degrees are what the thresholds are set in and what is worth watching while tuning them.
        public IReadOnlyList<LivePoint> LiveTemperatureHistory(TimeSpan window) {
            var since = DateTime.UtcNow - window;
            var points = new List<LivePoint>();
            foreach (var sample in liveSky.Snapshot()) {
                if (sample.Utc >= since && !double.IsNaN(sample.Sky)) {
                    points.Add(new LivePoint(sample.Utc, sample.Sky));
                }
            }
            return points;
        }

        private (SkyState state, double percent, double excess, string issue) ComputeLive(LiveSkyReading reading, DateTime now, SkyState current) {
            var source = settings.LiveSource;
            if (source == LiveSkySource.None) {
                return (SkyState.Unknown, double.NaN, double.NaN, null);
            }
            if (!reading.Available) {
                return (SkyState.Unknown, double.NaN, double.NaN, reading.Issue);
            }
            if (source == LiveSkySource.CloudCover) {
                if (double.IsNaN(reading.CloudCover)) {
                    return (SkyState.Unknown, double.NaN, double.NaN, "Device reports no cloud cover");
                }
                return (SkyStateBlender.Classify(reading.CloudCover, settings.MaxCloudCoverPercent, settings.OvercastCloudCoverPercent),
                    reading.CloudCover, double.NaN, null);
            }
            if (double.IsNaN(reading.Sky)) {
                return (SkyState.Unknown, double.NaN, double.NaN, "Device reports no sky temperature");
            }
            var mapping = ActiveSkyMapping();
            var context = ContextAt(now, reading.Ambient, reading.Humidity);
            var (clearTo, overcastFrom) = mapping.Boundaries(context);
            var state = SkyStateBlender.ClassifyTemperature(reading.Sky, clearTo, overcastFrom, current);
            return state == SkyState.Unknown
                ? (state, double.NaN, double.NaN, "Sky temperature mapping undefined")
                : (state, double.NaN, mapping.Excess(reading.Sky, context), null);
        }

        // Which baselines apply to a reading: where the sun was, and how much water was in the air. The site
        // comes from the forecast snapshot, the only place this service already knows it; without one the sun
        // altitude is unknown, which reads as night and gives the behaviour this had before bands existed.
        private SkyContext ContextAt(DateTime utc, double ambient, double humidity) {
            var sunAltitude = double.NaN;
            var snapshot = forecastService.Latest;
            if (snapshot != null && !double.IsNaN(snapshot.Latitude) && !double.IsNaN(snapshot.Longitude)) {
                var observer = new ObserverInfo { Latitude = snapshot.Latitude, Longitude = snapshot.Longitude };
                sunAltitude = AstroUtil.GetSunAltitude(utc.ToLocalTime(), observer);
            }
            return new SkyContext(sunAltitude, SkyCalibration.DewPoint(ambient, humidity), ambient);
        }

        private async Task Loop(CancellationToken token) {
            while (!token.IsCancellationRequested) {
                try {
                    await Evaluate(token);
                    await recorder.LabelPending(token);
                } catch (OperationCanceledException) when (token.IsCancellationRequested) {
                    return;
                } catch (Exception ex) {
                    Logger.Error("Clear-O-Meter: sky state evaluation failed", ex);
                }
                try {
                    await Task.Delay(EvaluationInterval, token);
                } catch (OperationCanceledException) {
                    return;
                }
            }
        }

        private CancellationTokenSource pendingSettingsEvaluation;
        public static readonly TimeSpan SettingsSettleDelay = TimeSpan.FromMilliseconds(300);

        private void EvaluateSoon() {
            try {
                pendingSettingsEvaluation?.Cancel();
                pendingSettingsEvaluation = CancellationTokenSource.CreateLinkedTokenSource(loopCts.Token);
                var token = pendingSettingsEvaluation.Token;
                _ = Task.Run(async () => {
                    try {
                        await Task.Delay(SettingsSettleDelay, token);
                        await Evaluate(token);
                    } catch (OperationCanceledException) {
                    } catch (Exception ex) {
                        Logger.Error("Clear-O-Meter: re-evaluating after a settings change failed", ex);
                    }
                });
            } catch (ObjectDisposedException) {
            }
        }

        private void Settings_PropertyChanged(object sender, PropertyChangedEventArgs e) {
            if (string.IsNullOrEmpty(e.PropertyName)) {
                recorder.OpenStore();
                RecomputeCalibration();
                debouncer.Reset();
            } else if (e.PropertyName == nameof(ClearOMeterSettings.LiveSource)) {
                debouncer.Reset();
            } else if (AffectsCalibration(e.PropertyName)) {
                // The anchors are chosen by the thresholds, so a change to them is a different fit on the same hours -
                // worth doing at once rather than waiting for the button.
                RecomputeCalibration();
            }

            // Every setting feeds the state one way or another - thresholds, metric, mapping, site, twilight - so any
            // change re-evaluates rather than waiting up to 30s for the next tick.
            if (e.PropertyName != nameof(ClearOMeterSettings.Revision)) {
                EvaluateSoon();
            }
            RaisePropertyChanged(nameof(MappingDescription));
        }

        public void Dispose() {
            loopCts.Cancel();
            settings.PropertyChanged -= Settings_PropertyChanged;
        }
    }
}
