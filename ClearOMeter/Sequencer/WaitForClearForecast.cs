using Newtonsoft.Json;
using NINA.Core.Model;
using NINA.Core.Utility;
using NINA.Equipment.Interfaces.Mediator;
using NINA.Plugin.ClearOMeter.DarkTime;
using NINA.Plugin.ClearOMeter.Forecast;
using NINA.Plugin.ClearOMeter.Notifications;
using NINA.Plugin.ClearOMeter.Settings;
using NINA.Profile.Interfaces;
using NINA.Sequencer.SequenceItem;
using NINA.Sequencer.Validations;
using System;
using System.Collections.Generic;
using System.ComponentModel.Composition;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace NINA.Plugin.ClearOMeter.Sequencer {

    public sealed class WaitUntilOption {

        public WaitUntilOption(WaitUntil value, string label, string description) {
            Value = value;
            Label = label;
            Description = description;
        }

        public WaitUntil Value { get; }
        public string Label { get; }
        public string Description { get; }

        public override string ToString() => Label;
    }

    // One entry in the search-window list: a fixed number of hours, or the rest of the night.
    public sealed class SearchWindowOption {

        public SearchWindowOption(int hours, string label) {
            Hours = hours;
            Label = label;
        }

        public int Hours { get; }
        public string Label { get; }

        public override string ToString() => Label;
    }

    [ExportMetadata("Name", "Wait Until Clear Forecast")]
    [ExportMetadata("Description", "Waits until the forecast has at least N consecutive clear hours within the chosen window")]
    [ExportMetadata("Icon", "ClearOMeterClearForecastSVG")]
    [ExportMetadata("Category", "Clear-O-Meter")]
    [Export(typeof(ISequenceItem))]
    [JsonObject(MemberSerialization.OptIn)]
    public class WaitForClearForecast : SequenceItem, IValidatable {
        public static readonly TimeSpan PollInterval = TimeSpan.FromMinutes(5);

        // Re-checked this often while waiting, so a settings change or a fresh forecast moves the release time
        // promptly instead of at the end of the poll interval.
        public static readonly TimeSpan ResponsivenessSlice = TimeSpan.FromSeconds(5);

        // However short the configured interval, reports never go out faster than this.
        public const int MinimumNotifyIntervalSeconds = 30;

        // Holding for a clear time has a time worth showing; waiting for the forecast to change does not.
        public static string StatusFor(DateTime? holdUntil) {
            return holdUntil == null
                ? WaitBanner
                : string.Format(CultureInfo.InvariantCulture, "{0} ({1:HH:mm})", WaitBanner, holdUntil.Value);
        }

        public const string WaitBanner = "\u23f0 WAIT UNTIL CLEAR FORECAST";

        // 0 means "the rest of the night": the current dark window, or the next one when it is still daylight.
        public const int NightWindowHours = 0;
        public const int MaxWindowHours = 24;

        public static readonly TimeSpan LiveWindow = TimeSpan.FromMinutes(90);
        public const int ChartPastHours = 2;

        private readonly IProfileService profileService;
        private readonly IWeatherDataMediator weatherDataMediator;
        private readonly ClearOMeterRuntime runtime;

        [ImportingConstructor]
        public WaitForClearForecast(IProfileService profileService, IWeatherDataMediator weatherDataMediator) {
            this.profileService = profileService;
            this.weatherDataMediator = weatherDataMediator;
            runtime = ClearOMeterRuntime.Get(profileService, weatherDataMediator);
            clearHours = runtime.Settings.MinimumClearHours;
            Charts = new SequenceChartPanel(runtime, LiveWindow, ChartPastHours, MaxWindowHours);
        }

        private WaitForClearForecast(WaitForClearForecast cloneMe) : this(cloneMe.profileService, cloneMe.weatherDataMediator) {
            CopyMetaData(cloneMe);
        }

        public override object Clone() {
            return new WaitForClearForecast(this) {
                ClearHours = ClearHours,
                WindowHours = WindowHours,
                Until = Until,
                OffsetMinutes = OffsetMinutes,
                ShowCharts = ShowCharts
            };
        }

        public SequenceChartPanel Charts { get; }

        private int clearHours;

        [JsonProperty]
        public int ClearHours {
            get => clearHours;
            set {
                clearHours = value;
                RaisePropertyChanged();
            }
        }

        private int windowHours = NightWindowHours;

        [JsonProperty]
        public int WindowHours {
            get => windowHours;
            set {
                windowHours = SnapWindowHours(value);
                RaisePropertyChanged();
            }
        }

        // Declared before Windows: static fields initialise in textual order, and Windows is built from this.
        public static readonly IReadOnlyList<int> WindowHourSteps = new[] { 3, 6, 9, 12, 18, 24 };

        public static readonly IReadOnlyList<SearchWindowOption> Windows = BuildWindowOptions();

        public IReadOnlyList<SearchWindowOption> WindowOptions => Windows;

        private static IReadOnlyList<SearchWindowOption> BuildWindowOptions() {
            var options = new List<SearchWindowOption> { new SearchWindowOption(NightWindowHours, "For the night") };
            foreach (var hours in WindowHourSteps) {
                options.Add(new SearchWindowOption(hours, $"Next {hours} hours"));
            }
            return options;
        }

        // Sequences saved with the old hour-by-hour list may hold a value no longer offered. It moves up to the next
        // one that is, so the combo still shows a choice and the window never covers less than it did.
        public static int SnapWindowHours(int hours) {
            if (hours <= 0) {
                return NightWindowHours;
            }
            foreach (var step in WindowHourSteps) {
                if (hours <= step) {
                    return step;
                }
            }
            return MaxWindowHours;
        }

        private WaitUntil until = WaitUntil.ForecastClear;

        [JsonProperty]
        public WaitUntil Until {
            get => until;
            set {
                until = value;
                RaisePropertyChanged();
                RaisePropertyChanged(nameof(OffsetEnabled));
            }
        }

        public static readonly IReadOnlyList<WaitUntilOption> WaitModes = new List<WaitUntilOption> {
            new WaitUntilOption(WaitUntil.ForecastClear, "Clear (immediate)",
                "Continue as soon as the forecast contains the required clear hours, even if they start later."),
            new WaitUntilOption(WaitUntil.ForecastClearTime, "Clear time",
                "Hold until those clear hours actually begin, shifted by the offset below.")
        };

        public IReadOnlyList<WaitUntilOption> UntilOptions => WaitModes;

        public bool OffsetEnabled => Until == WaitUntil.ForecastClearTime;

        private int offsetMinutes;

        // Applied to the start of the clear run: negative stops the wait that many minutes early.
        [JsonProperty]
        public int OffsetMinutes {
            get => offsetMinutes;
            set {
                offsetMinutes = value;
                RaisePropertyChanged();
            }
        }

        private bool showCharts;

        [JsonProperty]
        public bool ShowCharts {
            get => showCharts;
            set {
                showCharts = value;
                RaisePropertyChanged();
                RaisePropertyChanged(nameof(ChartsVisibility));
                RaisePropertyChanged(nameof(SparklineVisibility));
                Charts.Refresh(showCharts, force: true);
            }
        }

        // The charts sit outside the expander so they can span the full width, so they follow its state by hand.
        // The thumbnails are the same charts in miniature, so the two never show at once.
        public Visibility ChartsVisibility => ShowCharts ? Visibility.Visible : Visibility.Collapsed;

        public Visibility SparklineVisibility => ShowCharts ? Visibility.Collapsed : Visibility.Visible;

        private string status = string.Empty;

        public string ForecastStatus {
            get => status;
            private set {
                status = value;
                RaisePropertyChanged();
            }
        }

        private string verdict = "waiting";

        public string Verdict {
            get => verdict;
            private set {
                verdict = value;
                RaisePropertyChanged();
            }
        }

        private string windowText = string.Empty;

        public string WindowText {
            get => windowText;
            private set {
                windowText = value;
                RaisePropertyChanged();
            }
        }

        private IList<string> issues = new List<string>();

        public IList<string> Issues {
            get => issues;
            set {
                issues = value;
                RaisePropertyChanged();
            }
        }

        // The window to search for a clear run: a fixed number of hours from now, or the rest of the night.
        public (DateTime from, DateTime to)? ResolveWindow(DateTime now, out string issue) {
            issue = null;
            if (WindowHours > 0) {
                return (now, now.AddHours(WindowHours));
            }
            var dark = runtime.DarkTime.Calculate(now, runtime.Settings.Site, runtime.Settings.Twilight);
            if (dark.Window == null) {
                issue = $"No {runtime.Settings.Twilight.ToString().ToLowerInvariant()} dark window found within the next {DarkTimeCalculator.SearchNights} nights";
                return null;
            }
            return dark.IsDark ? (now, dark.Window.End) : (dark.Window.Start, dark.Window.End);
        }

        public bool Validate() {
            var i = new List<string>();
            if (ClearHours < 1) {
                i.Add("Clear hours must be at least 1");
            }
            var window = ResolveWindow(DateTime.Now, out var issue);
            if (issue != null) {
                i.Add(issue);
            } else if (window != null && (window.Value.to - window.Value.from).TotalHours < ClearHours) {
                var length = (window.Value.to - window.Value.from).TotalHours;
                i.Add($"The window is {length:0.0}h, shorter than the {ClearHours} clear hours required");
            }
            Issues = i;

            // N.I.N.A. validates the whole sequence every few seconds, which is what keeps this block current while it
            // is only sitting in the sequence. Uses the cached forecast - no fetch - so the UI thread never waits.
            RefreshVerdict(window);
            Charts.Refresh(ShowCharts);

            return i.Count == 0;
        }

        // What the instruction would do if it ran right now, evaluated against the last fetched forecast.
        private void RefreshVerdict((DateTime from, DateTime to)? window) {
            try {
                if (window == null) {
                    WindowText = "no window";
                    ForecastStatus = "No dark window found";
                    Verdict = "waiting";
                    return;
                }
                WindowText = WindowHours > 0
                    ? string.Format(CultureInfo.InvariantCulture, "{0:HH:mm} - {1:HH:mm}", window.Value.from, window.Value.to)
                    : string.Format(CultureInfo.InvariantCulture, "night {0:ddd HH:mm} - {1:HH:mm}", window.Value.from, window.Value.to);

                var snapshot = runtime.Forecast.Latest;
                if (snapshot == null) {
                    ForecastStatus = "Waiting for the first forecast";
                    Verdict = "waiting";
                    return;
                }
                var result = ForecastEvaluator.FindClearRun(snapshot, window.Value.from.ToUniversalTime(), window.Value.to.ToUniversalTime(), ClearHours, runtime.Thresholds);
                ForecastStatus = result.Reason;
                Verdict = result.IsClear ? ClearFrom(result) : Shorten(result);
            } catch (Exception ex) {
                ForecastStatus = $"Forecast check failed: {ex.Message}";
                Verdict = "waiting";
            }
        }

        // The block shows one line, so the verdict carries the number that matters rather than a sentence.
        private string Shorten(ClearRunResult result) {
            var longest = ForecastEvaluator.LongestClearRun(result.CheckedHours, runtime.Thresholds);
            return result.CheckedHours.Count == 0
                ? "no forecast"
                : string.Format(CultureInfo.InvariantCulture, "waiting, best {0}h of {1}h", longest, ClearHours);
        }

        // "2 hours clear from 22:00", with the offset folded in when the instruction waits for that time to arrive.
        private string ClearFrom(ClearRunResult result) {
            var start = ReleaseTime(result);
            return string.Format(CultureInfo.InvariantCulture, "{0} hour{1} clear from {2:HH:mm}",
                ClearHours, ClearHours == 1 ? string.Empty : "s", start);
        }

        // When the wait may end: immediately on finding a run, or at the run's start shifted by the offset.
        public DateTime ReleaseTime(ClearRunResult result) {
            return ReleaseTimeFor(result.WindowStartUtc.ToLocalTime(), Until, OffsetMinutes);
        }

        public static DateTime ReleaseTimeFor(DateTime runStartLocal, WaitUntil until, int offsetMinutes) {
            return until == WaitUntil.ForecastClearTime ? runStartLocal.AddMinutes(offsetMinutes) : runStartLocal;
        }

        public override async Task Execute(IProgress<ApplicationStatus> progress, CancellationToken token) {
            var announced = false;
            var reported = false;
            var lastReport = DateTime.MinValue;
            var lastSignature = (string)null;

            while (true) {
                token.ThrowIfCancellationRequested();
                var window = ResolveWindow(DateTime.Now, out var issue);
                if (window == null) {
                    throw new SequenceEntityFailedException(issue);
                }

                var thresholds = runtime.Thresholds;
                var from = window.Value.from.ToUniversalTime();
                var to = window.Value.to.ToUniversalTime();
                var snapshot = await runtime.Forecast.Get(runtime.ActiveModel, runtime.Settings.Site, to.AddHours(1), token);
                var result = ForecastEvaluator.FindClearRun(snapshot, from, to, ClearHours, thresholds);
                ForecastStatus = result.Reason;
                Verdict = result.IsClear ? ClearFrom(result) : Shorten(result);

                // A forecast that moves while the sequence is held is news worth sending, whether it now clears the
                // gate or merely shifts the clear run. Not on the first pass: that forecast goes out below anyway.
                var signature = Signature(result, ForecastEvaluator.LongestClearRun(result.CheckedHours, thresholds));
                var changed = reported && signature != lastSignature;
                lastSignature = signature;

                DateTime? holdUntil = null;
                if (result.IsClear) {
                    var release = ReleaseTime(result);
                    if (Until == WaitUntil.ForecastClear || DateTime.Now >= release) {
                        // Nothing more to wait for, but the forecast still goes out: at the start because the run
                        // passed straight through, later because this is the change that ended the wait.
                        if (!reported || changed) {
                            await SendForecast(snapshot, window.Value, token);
                        }
                        Logger.Info($"Clear-O-Meter: {ForecastEvaluator.Report(result, thresholds)}");
                        return;
                    }
                    // The run is there but has not started yet: hold until its time, re-checking as the forecast moves.
                    ForecastStatus = $"{result.Reason} - holding until {release:HH:mm}";
                    holdUntil = release;
                }

                if (!announced) {
                    announced = true;
                    lastReport = DateTime.UtcNow;
                    await Notify(WaitBanner, token);
                }
                // After the banner, so the forecast reads as the reason for the wait rather than announcing it, and
                // the resume time follows the forecast it was read from.
                if (!reported || changed) {
                    reported = true;
                    await SendForecast(snapshot, window.Value, token);
                    await NotifyWaitUntil(holdUntil, token);
                }

                Logger.Debug($"Clear-O-Meter: {ForecastStatus}");
                lastReport = await WaitAndWatch(lastReport, holdUntil, progress, token);
            }
        }

        // Waits out the poll interval in slices, returning early when a setting changed or a new forecast arrived -
        // either can move the release time, and the block should not keep showing the old one.
        // The conditions report is sent from here rather than between polls, so its interval is honoured as set
        // instead of being rounded up to the next five-minute poll. Returns when the last report went out.
        private async Task<DateTime> WaitAndWatch(DateTime lastReport, DateTime? holdUntil, IProgress<ApplicationStatus> progress, CancellationToken token) {
            var revision = runtime.Settings.Revision;
            var fetched = runtime.Forecast.Latest?.FetchedUtc;
            var deadline = NextCheck(DateTime.UtcNow, holdUntil);

            while (DateTime.UtcNow < deadline) {
                token.ThrowIfCancellationRequested();
                if (DueForReport(lastReport, DateTime.UtcNow, runtime.Settings.NotifyIntervalSeconds)) {
                    lastReport = DateTime.UtcNow;
                    await Notify(null, token);
                }

                var slice = deadline - DateTime.UtcNow;
                // Progress -1 keeps N.I.N.A. from drawing a percentage for a wait with no known end: its status bar
                // binds only Value and Maximum, so a plugin cannot ask for an indeterminate bar.
                progress?.Report(new ApplicationStatus { Status = StatusFor(holdUntil), Progress = -1 });
                await CoreUtil.Wait(slice < ResponsivenessSlice ? slice : ResponsivenessSlice, token);
                if (runtime.Settings.Revision != revision || runtime.Forecast.Latest?.FetchedUtc != fetched) {
                    return lastReport;
                }
            }
            return lastReport;
        }

        // When to look at the forecast again: normally one poll interval away, but never later than a release time
        // that is already known. Polling straight past it is what left a wait for a clear time running minutes after
        // that time had come and gone.
        public static DateTime NextCheck(DateTime nowUtc, DateTime? holdUntil) {
            var deadline = nowUtc + PollInterval;
            if (holdUntil == null) {
                return deadline;
            }
            var release = holdUntil.Value.ToUniversalTime();
            return release < deadline ? release : deadline;
        }

        public static bool DueForReport(DateTime lastReport, DateTime now, int intervalSeconds) {
            var interval = TimeSpan.FromSeconds(Math.Max(MinimumNotifyIntervalSeconds, intervalSeconds));
            return now - lastReport >= interval;
        }

        // The banner is sent once when the wait begins; after that only the conditions line, on the configured
        // interval and with no prefix. Failures are logged and never interrupt the wait.
        private async Task Notify(string banner, CancellationToken token) {
            var settings = runtime.Settings;
            if (!settings.NotificationsEnabled) {
                return;
            }
            var channels = new List<NotificationChannel>();
            if (settings.NotifyDiscord) { channels.Add(NotificationChannel.Discord); }
            if (settings.NotifyTelegram) { channels.Add(NotificationChannel.Telegram); }
            if (channels.Count == 0) {
                return;
            }

            var conditions = ConditionsReport.Format(ConditionsGatherer.Gather(settings.Site, weatherDataMediator));
            var message = banner == null
                ? conditions
                : string.IsNullOrEmpty(conditions) ? banner : $"{banner}\n{conditions}";
            await SendToChannels(channels, message, token);
        }

        // The forecast the wait is based on, sent once when the instruction starts.
        private async Task SendForecast(ForecastSnapshot snapshot, (DateTime from, DateTime to) window, CancellationToken token) {
            var reported = runtime.CivilNight(DateTime.Now) ?? window;
            var message = ForecastReport.Format(snapshot, runtime.Thresholds, reported.from, reported.to, runtime.ActiveModel.DisplayName);
            await SendToChannels(EnabledChannels(), message, token);
        }

        // The resume time, sent straight after the forecast it was read from. Only when there is one to give: in
        // immediate mode the wait ends the moment a run appears, so no time is ever held for.
        private async Task NotifyWaitUntil(DateTime? holdUntil, CancellationToken token) {
            if (holdUntil == null) {
                return;
            }
            await SendToChannels(EnabledChannels(), WaitUntilBanner(holdUntil.Value), token);
        }

        public static string WaitUntilBanner(DateTime holdUntil) {
            return string.Format(CultureInfo.InvariantCulture, "⏰ WAIT UNTIL **{0:HH:mm}**", holdUntil);
        }

        private IReadOnlyList<NotificationChannel> EnabledChannels() {
            var settings = runtime.Settings;
            var channels = new List<NotificationChannel>();
            if (!settings.NotificationsEnabled) {
                return channels;
            }
            if (settings.NotifyDiscord) { channels.Add(NotificationChannel.Discord); }
            if (settings.NotifyTelegram) { channels.Add(NotificationChannel.Telegram); }
            return channels;
        }

        // What a waiting instruction actually cares about. The window start slides with the clock and the bars drop an
        // hour as the night passes, so neither belongs here: only a change in the verdict is worth a message.
        public static string Signature(ClearRunResult result, int longestClearRun) {
            return result.IsClear
                ? string.Format(CultureInfo.InvariantCulture, "clear@{0:O}", result.WindowStartUtc)
                : string.Format(CultureInfo.InvariantCulture, "waiting:{0}", longestClearRun);
        }

        private async Task SendToChannels(IReadOnlyList<NotificationChannel> channels, string message, CancellationToken token) {
            if (channels.Count == 0 || string.IsNullOrWhiteSpace(message)) {
                return;
            }
            foreach (var channel in channels) {
                var sent = await runtime.Notifier.Send(channel, message, token);
                if (!sent.Sent) {
                    Logger.Warning($"Clear-O-Meter: could not send the waiting notification to {channel}: {sent.Error}");
                }
            }
        }

        public override string ToString() {
            return $"Category: {Category}, Item: {nameof(WaitForClearForecast)}, ClearHours: {ClearHours}, Window: {(WindowHours > 0 ? WindowHours + "h" : "night")}";
        }
    }
}
