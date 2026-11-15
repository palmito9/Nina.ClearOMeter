using Newtonsoft.Json;
using NINA.Core.Model;
using NINA.Core.Utility;
using NINA.Equipment.Interfaces.Mediator;
using NINA.Plugin.ClearOMeter.DarkTime;
using NINA.Plugin.ClearOMeter.Notifications;
using NINA.Profile.Interfaces;
using NINA.Sequencer.SequenceItem;
using NINA.Sequencer.Validations;
using System;
using System.Collections.Generic;
using System.ComponentModel.Composition;
using System.Threading;
using System.Threading.Tasks;

namespace NINA.Plugin.ClearOMeter.Sequencer {

    [ExportMetadata("Name", "Notify Forecast")]
    [ExportMetadata("Description", "Sends the cloud forecast for the coming night through Ground Station")]
    [ExportMetadata("Icon", "ClearOMeterNotifyForecastSVG")]
    [ExportMetadata("Category", "Clear-O-Meter")]
    [Export(typeof(ISequenceItem))]
    [JsonObject(MemberSerialization.OptIn)]
    public class NotifyForecast : SequenceItem, IValidatable {
        private readonly IProfileService profileService;
        private readonly IWeatherDataMediator weatherDataMediator;
        private readonly ClearOMeterRuntime runtime;

        [ImportingConstructor]
        public NotifyForecast(IProfileService profileService, IWeatherDataMediator weatherDataMediator) {
            this.profileService = profileService;
            this.weatherDataMediator = weatherDataMediator;
            runtime = ClearOMeterRuntime.Get(profileService, weatherDataMediator);
        }

        private NotifyForecast(NotifyForecast cloneMe) : this(cloneMe.profileService, cloneMe.weatherDataMediator) {
            CopyMetaData(cloneMe);
        }

        public override object Clone() {
            return new NotifyForecast(this) {
                Prefix = Prefix,
                WindowHours = WindowHours
            };
        }

        private string prefix = string.Empty;

        // Optional text in front of the report, e.g. "Tonight" - the forecast strip itself is always appended.
        [JsonProperty]
        public string Prefix {
            get => prefix;
            set {
                prefix = value ?? string.Empty;
                RaisePropertyChanged();
                RaisePropertyChanged(nameof(Preview));
                RaisePropertyChanged(nameof(Summary));
            }
        }

        private int windowHours;

        // Zero means the coming night; anything else is that many hours from now.
        [JsonProperty]
        public int WindowHours {
            get => windowHours;
            set {
                windowHours = WaitForClearForecast.SnapWindowHours(value);
                RaisePropertyChanged();
                RaisePropertyChanged(nameof(Preview));
                RaisePropertyChanged(nameof(Summary));
            }
        }

        public IReadOnlyList<SearchWindowOption> WindowOptions => WaitForClearForecast.Windows;

        public string Preview => Compose();

        // The block shows the headline only: the bar strip is three lines and would make every block that tall.
        public string Summary {
            get {
                var preview = Preview;
                var line = preview.IndexOf('\n');
                return line < 0 ? preview : preview.Substring(0, line);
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
            var settings = runtime.Settings;
            if (!settings.NotificationsEnabled) {
                i.Add("Notifications are disabled in the Clear-O-Meter options");
            } else if (!runtime.Notifier.IsInstalled) {
                i.Add("Ground Station is not installed");
            } else if (EnabledChannels().Count == 0) {
                i.Add("No notification service is enabled in the Clear-O-Meter options");
            }
            if (ResolveWindow(DateTime.Now, out var issue) == null) {
                i.Add(issue);
            }
            Issues = i;
            RaisePropertyChanged(nameof(Preview));
            RaisePropertyChanged(nameof(Summary));
            return i.Count == 0;
        }

        private List<NotificationChannel> EnabledChannels() {
            var settings = runtime.Settings;
            var channels = new List<NotificationChannel>();
            if (settings.NotifyDiscord) {
                channels.Add(NotificationChannel.Discord);
            }
            if (settings.NotifyTelegram) {
                channels.Add(NotificationChannel.Telegram);
            }
            return channels;
        }

        // The stretch the report covers: a fixed number of hours from now, or the coming night.
        public (DateTime from, DateTime to)? ResolveWindow(DateTime now, out string issue) {
            issue = null;
            if (WindowHours > 0) {
                return (now, now.AddHours(WindowHours));
            }
            var night = runtime.CivilNight(now);
            if (night == null) {
                issue = $"No civil night found within the next {DarkTimeCalculator.SearchNights} nights";
                return null;
            }
            return night;
        }

        // Built from whatever forecast has already been fetched, so the block can show it without going to the network.
        public string Compose() {
            var window = ResolveWindow(DateTime.Now, out var issue);
            if (window == null) {
                return issue;
            }
            var message = ForecastReport.Format(runtime.Forecast.Latest, runtime.Thresholds,
                window.Value.from, window.Value.to, runtime.ActiveModel.DisplayName);
            return string.IsNullOrWhiteSpace(Prefix) ? message : $"{Prefix} {message}";
        }

        public override async Task Execute(IProgress<ApplicationStatus> progress, CancellationToken token) {
            var window = ResolveWindow(DateTime.Now, out var issue);
            if (window == null) {
                throw new SequenceEntityFailedException(issue);
            }

            var channels = EnabledChannels();
            if (!runtime.Settings.NotificationsEnabled || channels.Count == 0) {
                Logger.Info("Clear-O-Meter: notifications are disabled, nothing sent");
                return;
            }

            // Fetched rather than read from the cache blindly: a forecast message is worth the round trip.
            var snapshot = await runtime.Forecast.Get(runtime.ActiveModel, runtime.Settings.Site,
                window.Value.to.ToUniversalTime().AddHours(1), token);
            var message = ForecastReport.Format(snapshot, runtime.Thresholds,
                window.Value.from, window.Value.to, runtime.ActiveModel.DisplayName);
            if (!string.IsNullOrWhiteSpace(Prefix)) {
                message = $"{Prefix} {message}";
            }

            var failures = new List<string>();
            foreach (var channel in channels) {
                progress?.Report(new ApplicationStatus { Status = $"Sending the forecast to {channel}" });
                var result = await runtime.Notifier.Send(channel, message, token);
                if (result.Sent) {
                    Logger.Info($"Clear-O-Meter: forecast sent to {channel}: {message}");
                } else {
                    failures.Add($"{channel}: {result.Error}");
                }
            }

            if (failures.Count == channels.Count) {
                throw new SequenceEntityFailedException($"Could not send the forecast - {string.Join("; ", failures)}");
            }
            if (failures.Count > 0) {
                Logger.Warning($"Clear-O-Meter: some notifications failed - {string.Join("; ", failures)}");
            }
        }

        public override string ToString() {
            return $"Category: {Category}, Item: {nameof(NotifyForecast)}, Window: {(WindowHours > 0 ? WindowHours + "h" : "night")}";
        }
    }
}
