using NINA.Core.Utility;
using NINA.Equipment.Interfaces.Mediator;
using NINA.Plugin.ClearOMeter.DarkTime;
using NINA.Plugin.ClearOMeter.Forecast;
using NINA.Plugin.ClearOMeter.Influx;
using NINA.Plugin.ClearOMeter.Notifications;
using NINA.Plugin.ClearOMeter.Settings;
using NINA.Plugin.ClearOMeter.Sky;
using NINA.Profile.Interfaces;
using OxyPlot;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using System.Windows.Media;

namespace NINA.Plugin.ClearOMeter {

    // Process-wide state shared by the plugin manifest and all sequence entities.
    // Not a MEF [Export]: NINA's PluginLoader composes the manifest and the sequence entities in two separate
    // CompositionContainers, so a shared export would be instantiated twice (two recorders, two forecast caches).
    public sealed class ClearOMeterRuntime : IDisposable {
        private static readonly object gate = new object();
        private static ClearOMeterRuntime instance;

        private readonly IProfileService profileService;

        private ClearOMeterRuntime(IProfileService profileService, IWeatherDataMediator weatherDataMediator) {
            this.profileService = profileService;
            Settings = new ClearOMeterSettings(profileService);
            Forecast = new ForecastService(new OpenMeteoClient());
            DarkTime = new DarkTimeCalculator();
            LiveSky = new LiveSkyMonitor(weatherDataMediator, () => Settings.DevicePollingInterval);
            Recorder = new SkyHistoryRecorder(Settings, Forecast);
            LiveSky.SampleAdded += Recorder.OnSample;
            SkyState = new SkyStateService(Settings, Forecast, LiveSky, Recorder);
            Notifier = new DiscordWebhookNotifier(() => Settings.DiscordWebhookUrl);
            Influx = new InfluxWriter(() => InfluxConnection.From(Settings));
            InfluxExporter = new InfluxExporter(Settings, Forecast, SkyState, Recorder, Influx);

            if (Settings.AutoConnectWeatherDevice) {
                _ = AutoConnectOnce(weatherDataMediator);
            }
        }

        private static bool autoConnectAttempted;

        public static readonly TimeSpan AutoConnectReadyTimeout = TimeSpan.FromMinutes(2);
        public static readonly TimeSpan AutoConnectSettle = TimeSpan.FromSeconds(10);

        // One attempt per N.I.N.A. session. The runtime is built while plugins load, before the weather panel exists,
        // so it waits for the panel to report, then gives the equipment choosers a moment to finish their own startup
        // scan. A failure is only logged: the instructions already say the device is not connected.
        private static async Task AutoConnectOnce(IWeatherDataMediator mediator) {
            lock (gate) {
                if (autoConnectAttempted) {
                    return;
                }
                autoConnectAttempted = true;
            }
            try {
                var deadline = DateTime.UtcNow + AutoConnectReadyTimeout;
                while (mediator.GetInfo() == null && DateTime.UtcNow < deadline) {
                    await Task.Delay(TimeSpan.FromSeconds(1));
                }
                if (mediator.GetInfo()?.Connected == true) {
                    return;
                }

                // Rescan first, and wait for it. The panel reports long before its device list is built, and connecting
                // in that gap throws inside N.I.N.A. because no device is selected yet - which is what made this fail
                // on the slower starts. Rescanning both fills the list and reselects the profile's device, so the
                // connect that follows has something to connect to however long the rest of the start-up takes.
                var devices = await mediator.Rescan();
                if (devices == null || devices.Count == 0) {
                    Logger.Warning("Clear-O-Meter: auto connect found no weather devices; not retrying");
                    return;
                }
                await Task.Delay(AutoConnectSettle);
                if (mediator.GetInfo()?.Connected == true) {
                    return;
                }
                Logger.Info($"Clear-O-Meter: connecting the weather device (auto connect, {devices.Count} device(s) found)");
                var connected = await mediator.Connect();
                if (!connected) {
                    Logger.Warning("Clear-O-Meter: auto connect of the weather device failed; not retrying");
                }
            } catch (Exception ex) {
                Logger.Error("Clear-O-Meter: auto connect of the weather device failed; not retrying", ex);
            }
        }

        public static ClearOMeterRuntime Get(IProfileService profileService, IWeatherDataMediator weatherDataMediator) {
            lock (gate) {
                return instance ??= new ClearOMeterRuntime(profileService, weatherDataMediator);
            }
        }

        public static void Shutdown() {
            lock (gate) {
                instance?.Dispose();
                instance = null;
            }
        }

        public ClearOMeterSettings Settings { get; }
        public ForecastService Forecast { get; }
        public DarkTimeCalculator DarkTime { get; }
        public LiveSkyMonitor LiveSky { get; }
        public SkyHistoryRecorder Recorder { get; }
        public SkyStateService SkyState { get; }
        public DiscordWebhookNotifier Notifier { get; }
        public InfluxWriter Influx { get; }
        public InfluxExporter InfluxExporter { get; }

        public ForecastModel ActiveModel => ForecastModels.Resolve(Settings.ForecastModelId, Settings.Site);

        // The colours the charts draw in, taken from the colour schema N.I.N.A. is currently rendering with. Read
        // fresh every time rather than cached: switching theme changes this object, and a cached copy would leave
        // every chart in the old theme until the plugin was reloaded. Safe off the UI thread - these are plain
        // Color structs on the profile, not theme brushes, which is what forced the old dispatcher hop.
        public ForecastChartColors ChartColors {
            get {
                try {
                    var schema = profileService?.ActiveProfile?.ColorSchemaSettings?.ColorSchema;
                    if (schema == null) {
                        return new ForecastChartColors();
                    }
                    return new ForecastChartColors {
                        Primary = Convert(schema.PrimaryColor, OxyColors.White),
                        Secondary = Convert(schema.SecondaryColor, OxyColors.Gray),
                        Border = Convert(schema.BorderColor, OxyColors.Gray)
                    };
                } catch (Exception ex) {
                    Logger.Error("Clear-O-Meter: reading the colour schema failed", ex);
                    return new ForecastChartColors();
                }
            }
        }

        private static OxyColor Convert(Color color, OxyColor fallback) {
            return color.A == 0 ? fallback : OxyColor.FromArgb(color.A, color.R, color.G, color.B);
        }

        // A fresh PlotModel per call: OxyPlot binds a model to a single PlotView, so the options page and every
        // sequence condition showing the forecast each need their own instance of it.
        // The night a forecast message reports on: the full civil night, whatever twilight the gates are set to.
        // A report is about the night as a whole, so it starts at dusk even when half of it has already gone by.
        public (DateTime from, DateTime to)? CivilNight(DateTime now) {
            var windows = DarkTime.WindowsBetween(now.AddHours(-24), now.AddHours(36), Settings.Site, TwilightDefinition.Civil);
            var night = DarkTimeCalculator.PickNight(windows, now, end => DarkTime.Sunrise(end, Settings.Site));
            return night == null ? null : ((DateTime, DateTime)?)(night.Start, night.End);
        }

        public PlotModel BuildForecastChart(int pastHours, int futureHours) {
            var now = DateTime.Now;
            return BuildForecastChart(now.AddHours(-pastHours), now.AddHours(futureHours));
        }

        // Just the night in hand, on the same terms a forecast message reports it: dusk to sunrise, still last night
        // through the morning, tonight from the afternoon on. Falls back to the rolling window when the site has no
        // civil night to show, so the panel is never blank at high latitudes in summer.
        public PlotModel BuildNightForecastChart(int fallbackPastHours, int fallbackFutureHours) {
            var now = DateTime.Now;
            var night = CivilNight(now);
            return night == null
                ? BuildForecastChart(fallbackPastHours, fallbackFutureHours)
                : BuildForecastChart(night.Value.from, night.Value.to);
        }

        public PlotModel BuildForecastChart(DateTime from, DateTime to) {
            var now = DateTime.Now;
            to = ClipToCoverage(to, now);
            var windows = DarkTime.WindowsBetween(from, to, Settings.Site, Settings.Twilight);

            // Only the part of the window that has already happened can carry a reading. A chart that starts in the
            // future - tonight, seen in the afternoon - has no live history to overlay at all.
            var live = from < now ? LivePoints(now - from) : Array.Empty<LivePoint>();
            return ForecastChart.Build(Forecast.Latest, from, to, now, windows, ChartColors, live, Thresholds, ForecastLiveAxis(live));
        }

        // A model that offers eight days may deliver five, and what it delivers can change from one fetch to the
        // next. Rather than guess a horizon per model, the chart asks for the period chosen and is cut back to the
        // hours actually received - so an empty stretch is never drawn as if the forecast simply had nothing to say.
        private DateTime ClipToCoverage(DateTime to, DateTime now) {
            return ClipToCoverage(Forecast.Latest, to, now);
        }

        public static DateTime ClipToCoverage(ForecastSnapshot latest, DateTime to, DateTime now) {
            if (latest == null || !latest.IsValid || latest.Hours.Count == 0) {
                return to;
            }
            var coverage = latest.CoverageEndUtc.ToLocalTime();
            return coverage > now && coverage < to ? coverage : to;
        }

        // The right-hand axis for the forecast chart's live overlay, or null when the overlay already reads in percent
        // and can share the forecast's own axis.
        private LiveSecondaryAxis ForecastLiveAxis(IReadOnlyList<LivePoint> live) {
            if (Settings.LiveSource != LiveSkySource.SkyTemperature) {
                return null;
            }
            var (clearAt, overcastAt) = SkyDegreeThresholds();
            return ForecastChart.LiveDegreeAxis(live, clearAt, overcastAt);
        }

        // The sky temperatures that mean clear and overcast under the mapping actually in use. The state is decided
        // by the calibration whenever one is fitted and switched on, so the bands and colours have to follow it too:
        // reading them off the manual pair drew a reading the plugin was calling cloudy in the colour of a clear one.
        public (double clearAt, double overcastAt) SkyDegreeThresholds() {
            return DegreeThresholdsFor(SkyState.Calibration, Settings.UseSkyCalibration,
                Settings.ManualSkyClearAt, Settings.ManualSkyOvercastAt);
        }

        public static (double clearAt, double overcastAt) DegreeThresholdsFor(SkyCalibrationResult calibration,
                bool useCalibration, double manualClear, double manualOvercast) {
            if (useCalibration && calibration != null && calibration.IsValid) {
                var clear = calibration.ClearBaseline();
                var overcast = calibration.OvercastBaseline();
                if (!double.IsNaN(clear) && !double.IsNaN(overcast) && overcast > clear) {
                    return (clear, overcast);
                }
            }
            return (manualClear, manualOvercast);
        }

        // What the calibration has to work with: every recorded hour, the model's cloud cover against the reading.
        public PlotModel BuildCalibrationScatter() {
            return CalibrationChart.Build(Recorder.Store.Snapshot(), Settings.CloudMetric,
                Settings.MaxCloudCoverPercent, Settings.OvercastCloudCoverPercent, SkyState.Calibration, ChartColors);
        }

        // The same hours as degrees above a clear sky, where the seasons and the sensor's own drift have been
        // taken out and the two classes separate instead of smearing.
        public PlotModel BuildExcessScatter() {
            return CalibrationChart.BuildExcess(Recorder.Store.Snapshot(), Settings.CloudMetric,
                Settings.MaxCloudCoverPercent, Settings.OvercastCloudCoverPercent, SkyState.Calibration, ChartColors);
        }

        public PlotModel BuildLiveChart(TimeSpan window) {
            var now = DateTime.Now;
            return ForecastChart.BuildLive(LivePoints(window), now - window, now, LiveAxis(), ChartColors);
        }

        public PlotModel BuildLiveSparkline(TimeSpan window) {
            var now = DateTime.Now;
            return ForecastChart.BuildLiveSparkline(LivePoints(window), now - window, now, LiveAxis(), ChartColors);
        }

        private IReadOnlyList<LivePoint> LivePoints(TimeSpan window) {
            return Settings.LiveSource == LiveSkySource.SkyTemperature
                ? SkyState.LiveTemperatureHistory(window)
                : SkyState.LiveHistory(window);
        }

        // Degrees when the source is sky temperature, percent otherwise - axis, bands and labels all follow from this.
        private LiveAxisSpec LiveAxis() {
            if (Settings.LiveSource == LiveSkySource.SkyTemperature) {
                var (clearAt, overcastAt) = SkyDegreeThresholds();
                return new LiveAxisSpec {
                    ClearTo = clearAt,
                    OvercastFrom = overcastAt,
                    LabelFormat = "{0:0.0} °C"
                };
            }
            return new LiveAxisSpec {
                Clearest = 0d,
                Minimum = ForecastChart.YMinimum,
                Maximum = ForecastChart.YMaximum,
                ClearTo = Settings.MaxCloudCoverPercent,
                OvercastFrom = Settings.OvercastCloudCoverPercent,
                LabelFormat = "{0:0}%"
            };
        }

        public PlotModel BuildForecastSparkline(int pastHours, int futureHours) {
            var now = DateTime.Now;
            var from = now.AddHours(-pastHours);
            var to = now.AddHours(futureHours);
            var windows = DarkTime.WindowsBetween(from, to, Settings.Site, Settings.Twilight);
            return ForecastChart.BuildSparkline(Forecast.Latest, from, to, now, windows, ChartColors, Thresholds);
        }

        public ForecastThresholds Thresholds => ThresholdsFor(Settings, ActiveModel);

        // Tonight in two numbers, from the same stretches the chart shades, so the panel and the plot cannot
        // disagree about what is clear.
        public (double window, double total) TonightClearHours(DateTime now) {
            var night = CivilNight(now);
            if (night == null || Forecast.Latest == null || !Forecast.Latest.IsValid) {
                return (0d, 0d);
            }
            var stretches = ForecastChart.ClearStretches(Forecast.Latest, night.Value.from, night.Value.to, Thresholds);
            return ForecastChart.ClearHoursSummary(stretches, now);
        }

        // One wording for every panel and block that shows it, so they cannot drift apart.
        public string TonightSummary(DateTime now) {
            var (window, total) = TonightClearHours(now);
            return total <= 0d
                ? "No clear hours tonight"
                : string.Format(CultureInfo.InvariantCulture, "τ {0:0.0}h — Σ {1:0.0}h clear tonight", window, total);
        }

        // τ for the single continuous stretch - the conventional symbol for a duration - and Σ for the sum of them
        // all. With both terms named, the dash between them cannot be read as a range the way a bare "2.1 - 5.3"
        // could, and the tooltip says what each one is.
        public const string TonightTooltip =
            "τ: the first run of consecutive clear hours. Σ: the total clear hours for the night.";

        public static ForecastThresholds ThresholdsFor(ClearOMeterSettings settings, ForecastModel model) {
            return new ForecastThresholds(settings.MaxCloudCoverPercent, settings.MaxPrecipitationProbabilityPercent,
                settings.OvercastCloudCoverPercent, model.SupportsPrecipitationProbability, settings.CloudMetric);
        }

        public DarkTimeInfo CurrentDarkTime() {
            return DarkTime.Calculate(DateTime.Now, Settings.Site, Settings.Twilight);
        }

        public void Dispose() {
            SkyState.Dispose();
            LiveSky.SampleAdded -= Recorder.OnSample;
            LiveSky.Dispose();
            InfluxExporter.Dispose();
            Influx.Dispose();
        }
    }
}
