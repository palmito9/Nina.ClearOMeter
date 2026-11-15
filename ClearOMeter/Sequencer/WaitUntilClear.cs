using Newtonsoft.Json;
using NINA.Core.Model;
using NINA.Core.Utility;
using NINA.Equipment.Interfaces.Mediator;
using NINA.Plugin.ClearOMeter.Notifications;
using NINA.Plugin.ClearOMeter.Settings;
using NINA.Profile.Interfaces;
using NINA.Sequencer.SequenceItem;
using NINA.Sequencer.Validations;
using System;
using System.Collections.Generic;
using System.ComponentModel.Composition;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace NINA.Plugin.ClearOMeter.Sequencer {

    // Holds the sequence until the sky itself reads Clear. Where Wait Until Clear Forecast asks the model what the
    // night will do, this one asks the weather device what it is doing now, through the same state the Loop While
    // conditions test - so the two always agree about what "clear" means.
    [ExportMetadata("Name", "Wait Until Clear")]
    [ExportMetadata("Description", "Waits until the weather device reads Clear")]
    [ExportMetadata("Icon", "ClearOMeterClearLiveSVG")]
    [ExportMetadata("Category", "Clear-O-Meter")]
    [Export(typeof(ISequenceItem))]
    [JsonObject(MemberSerialization.OptIn)]
    public class WaitUntilClear : SequenceItem, IValidatable {
        public const string WaitBanner = "⏰ WAIT UNTIL CLEAR";

        // The blended state is re-evaluated every ten seconds, so checking it faster than that would only repeat
        // the same answer.
        public static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(10);

        public const int ChartPastHours = 2;
        public const int ChartFutureHours = 24;
        public static readonly TimeSpan LiveWindow = TimeSpan.FromMinutes(90);

        private readonly IProfileService profileService;
        private readonly IWeatherDataMediator weatherDataMediator;
        private readonly ClearOMeterRuntime runtime;

        [ImportingConstructor]
        public WaitUntilClear(IProfileService profileService, IWeatherDataMediator weatherDataMediator) {
            this.profileService = profileService;
            this.weatherDataMediator = weatherDataMediator;
            runtime = ClearOMeterRuntime.Get(profileService, weatherDataMediator);
            Charts = new SequenceChartPanel(runtime, LiveWindow, ChartPastHours, ChartFutureHours);
        }

        private WaitUntilClear(WaitUntilClear cloneMe) : this(cloneMe.profileService, cloneMe.weatherDataMediator) {
            CopyMetaData(cloneMe);
        }

        public override object Clone() {
            return new WaitUntilClear(this) {
                ShowCharts = ShowCharts
            };
        }

        public SequenceChartPanel Charts { get; }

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

        // What the device is reading and what it comes to, which is all this instruction waits on.
        public string LiveText => runtime.SkyState.LiveSummary;

        // The full charts and the thumbnails are the same thing at two sizes, so only one of them is ever shown.
        public Visibility ChartsVisibility => ShowCharts ? Visibility.Visible : Visibility.Collapsed;

        public Visibility SparklineVisibility => ShowCharts ? Visibility.Collapsed : Visibility.Visible;

        private SkyState currentState = SkyState.Unknown;

        public SkyState CurrentState {
            get => currentState;
            private set {
                currentState = value;
                RaisePropertyChanged();
            }
        }

        private string statusText = string.Empty;

        public string StatusText {
            get => statusText;
            private set {
                statusText = value;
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

        public bool Validate() {
            var i = new List<string>();
            if (runtime.Settings.LiveSource == LiveSkySource.None) {
                i.Add("No live sky source is selected in the Clear-O-Meter options, so the sky can never read clear");
            } else if (!runtime.LiveSky.Connected) {
                i.Add("Weather device not connected");
            }
            Issues = i;

            // N.I.N.A. validates in the background every few seconds, so this is what keeps the block current while
            // the sequence is not running. The last evaluated state is read rather than forced, so the UI thread
            // never waits on the device.
            CurrentState = runtime.SkyState.State;
            StatusText = runtime.SkyState.StatusText;
            RaisePropertyChanged(nameof(LiveText));
            Charts.Refresh(ShowCharts);
            return i.Count == 0;
        }

        public override async Task Execute(IProgress<ApplicationStatus> progress, CancellationToken token) {
            var announced = false;
            var lastReport = DateTime.MinValue;

            while (true) {
                token.ThrowIfCancellationRequested();
                var state = runtime.SkyState.GetState();
                CurrentState = state;
                StatusText = runtime.SkyState.StatusText;

                if (state == SkyState.Clear) {
                    Logger.Info($"Clear-O-Meter: sky is Clear, continuing ({runtime.SkyState.LastReason})");
                    return;
                }

                if (!announced) {
                    announced = true;
                    lastReport = DateTime.UtcNow;
                    await Notify(WaitBanner, token);
                } else if (WaitForClearForecast.DueForReport(lastReport, DateTime.UtcNow, runtime.Settings.NotifyIntervalSeconds)) {
                    lastReport = DateTime.UtcNow;
                    await Notify(null, token);
                }

                Logger.Debug($"Clear-O-Meter: waiting for a clear sky, currently {state}");
                // Progress -1 rather than a percentage: a wait with no known end has nothing honest to fill a bar with.
                progress?.Report(new ApplicationStatus { Status = WaitBanner, Progress = -1 });
                await CoreUtil.Wait(PollInterval, token);
            }
        }

        // The banner once when the wait begins, then the conditions on their own at the interval set in the options.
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
            if (string.IsNullOrWhiteSpace(message)) {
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
            return $"Category: {Category}, Item: {nameof(WaitUntilClear)}, Current: {CurrentState}";
        }
    }
}
