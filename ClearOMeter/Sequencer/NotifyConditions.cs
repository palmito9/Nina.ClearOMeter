using Newtonsoft.Json;
using NINA.Astrometry;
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
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace NINA.Plugin.ClearOMeter.Sequencer {

    [ExportMetadata("Name", "Notify Conditions")]
    [ExportMetadata("Description", "Sends the current sky and weather conditions through Ground Station")]
    [ExportMetadata("Icon", "ClearOMeterNotifyLiveSVG")]
    [ExportMetadata("Category", "Clear-O-Meter")]
    [Export(typeof(ISequenceItem))]
    [JsonObject(MemberSerialization.OptIn)]
    public class NotifyConditions : SequenceItem, IValidatable {
        private readonly IProfileService profileService;
        private readonly IWeatherDataMediator weatherDataMediator;
        private readonly ClearOMeterRuntime runtime;

        [ImportingConstructor]
        public NotifyConditions(IProfileService profileService, IWeatherDataMediator weatherDataMediator) {
            this.profileService = profileService;
            this.weatherDataMediator = weatherDataMediator;
            runtime = ClearOMeterRuntime.Get(profileService, weatherDataMediator);
        }

        private NotifyConditions(NotifyConditions cloneMe) : this(cloneMe.profileService, cloneMe.weatherDataMediator) {
            CopyMetaData(cloneMe);
        }

        public override object Clone() {
            return new NotifyConditions(this) {
                Prefix = Prefix
            };
        }

        private string prefix = string.Empty;

        // Optional text in front of the report, e.g. "Session start" - the conditions line itself is always appended.
        [JsonProperty]
        public string Prefix {
            get => prefix;
            set {
                prefix = value ?? string.Empty;
                RaisePropertyChanged();
                RaisePropertyChanged(nameof(Preview));
            }
        }

        public string Preview => Compose();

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
            Issues = i;
            RaisePropertyChanged(nameof(Preview));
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

        public string Compose() {
            var message = ConditionsReport.Format(Gather());
            return string.IsNullOrWhiteSpace(Prefix) ? message : $"{Prefix} {message}";
        }

        public ConditionsData Gather() {
            return ConditionsGatherer.Gather(runtime.Settings.Site, weatherDataMediator);
        }

        public override async Task Execute(IProgress<ApplicationStatus> progress, CancellationToken token) {
            var message = Compose();
            var channels = EnabledChannels();
            if (!runtime.Settings.NotificationsEnabled || channels.Count == 0) {
                Logger.Info("Clear-O-Meter: notifications are disabled, nothing sent");
                return;
            }

            var failures = new List<string>();
            foreach (var channel in channels) {
                progress?.Report(new ApplicationStatus { Status = $"Sending conditions to {channel}" });
                var result = await runtime.Notifier.Send(channel, message, token);
                if (result.Sent) {
                    Logger.Info($"Clear-O-Meter: conditions sent to {channel}: {message}");
                } else {
                    failures.Add($"{channel}: {result.Error}");
                }
            }

            if (failures.Count == channels.Count) {
                throw new SequenceEntityFailedException($"Could not send the conditions - {string.Join("; ", failures)}");
            }
            if (failures.Count > 0) {
                Logger.Warning($"Clear-O-Meter: some notifications failed - {string.Join("; ", failures)}");
            }
        }

        public override string ToString() {
            return $"Category: {Category}, Item: {nameof(NotifyConditions)}, Channels: {string.Join("+", EnabledChannels())}";
        }
    }
}
