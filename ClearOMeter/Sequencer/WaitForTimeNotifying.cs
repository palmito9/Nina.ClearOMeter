using Newtonsoft.Json;
using NINA.Core.Model;
using NINA.Core.Utility;
using NINA.Equipment.Interfaces.Mediator;
using NINA.Plugin.ClearOMeter.Notifications;
using NINA.Profile.Interfaces;
using NINA.Sequencer.SequenceItem;
using NINA.Sequencer.SequenceItem.Utility;
using NINA.Sequencer.Utility.DateTimeProvider;
using System;
using System.Collections.Generic;
using System.ComponentModel.Composition;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;

namespace NINA.Plugin.ClearOMeter.Sequencer {

    // N.I.N.A.'s own Wait For Time, which reports the conditions while it waits. Derived rather than rewritten, so
    // the time source list, the rollover handling, the offset and the estimated duration are the same code and stay
    // the same as N.I.N.A. changes them; only the waiting itself is extended.
    //
    // The wait keeps N.I.N.A.'s countdown on the status line. The reports deliberately never touch it: they are a
    // courtesy sent elsewhere, and a "sending to Discord" flicker every few minutes would bury the countdown that
    // the instruction is actually there to show.
    [ExportMetadata("Name", "Wait for Time (Notify)")]
    [ExportMetadata("Description", "Waits for a time like N.I.N.A.'s Wait For Time, sending the conditions through Ground Station while it waits")]
    [ExportMetadata("Icon", "ClearOMeterWaitTimeNotifySVG")]
    [ExportMetadata("Category", "Clear-O-Meter")]
    [Export(typeof(ISequenceItem))]
    [JsonObject(MemberSerialization.OptIn)]
    public class WaitForTimeNotifying : WaitForTime {
        private readonly IProfileService profileService;
        private readonly IWeatherDataMediator weatherDataMediator;
        private readonly ClearOMeterRuntime runtime;

        [ImportingConstructor]
        public WaitForTimeNotifying(IList<IDateTimeProvider> dateTimeProviders, IProfileService profileService,
                IWeatherDataMediator weatherDataMediator) : base(dateTimeProviders) {
            this.profileService = profileService;
            this.weatherDataMediator = weatherDataMediator;
            runtime = ClearOMeterRuntime.Get(profileService, weatherDataMediator);
        }

        private WaitForTimeNotifying(WaitForTimeNotifying cloneMe)
                : this(cloneMe.DateTimeProviders, cloneMe.profileService, cloneMe.weatherDataMediator) {
            CopyMetaData(cloneMe);
            SelectedProvider = cloneMe.SelectedProvider;
        }

        public override object Clone() {
            return new WaitForTimeNotifying(this) {
                Hours = Hours,
                Minutes = Minutes,
                Seconds = Seconds,
                MinutesOffset = MinutesOffset
            };
        }

        public override async Task Execute(IProgress<ApplicationStatus> progress, CancellationToken token) {
            var remaining = GetEstimatedDuration();
            var label = StatusLabel(DateTime.Now + remaining, Source());

            // The reports run beside the wait rather than inside it, and are handed no progress of their own: the
            // status line belongs to the countdown. The wait itself is the base class's single line of work, spelled
            // out here only to carry a status that names the time and where it came from instead of "Waiting".
            using (var reporting = CancellationTokenSource.CreateLinkedTokenSource(token)) {
                var reports = Report(remaining, reporting.Token);
                try {
                    await CoreUtil.Wait(remaining, true, token, progress, label);
                } finally {
                    reporting.Cancel();
                    try {
                        await reports;
                    } catch (OperationCanceledException) {
                    }
                }
            }
        }

        // Where the time came from, for the people reading the message and the status line: "Nautical Dusk - 60".
        // Empty for a plain time, where the time itself is the whole story.
        public string Source() {
            return SourceOf(SelectedProvider?.Name, HasFixedTimeProvider, MinutesOffset);
        }

        public static string SourceOf(string providerName, bool fixedProvider, int minutesOffset) {
            if (!fixedProvider || string.IsNullOrWhiteSpace(providerName)) {
                return string.Empty;
            }
            if (minutesOffset == 0) {
                return providerName;
            }
            return string.Format(CultureInfo.InvariantCulture, "{0} {1} {2}m",
                providerName, minutesOffset < 0 ? "-" : "+", Math.Abs(minutesOffset));
        }

        // The opening line of the message. The source is set off by the same em dash the conditions report uses
        // between its sections, and underlined, because run together the time and its source are hard to read.
        public static string Announcement(DateTime target, string source) {
            var banner = WaitForClearForecast.WaitUntilBanner(target);
            return string.IsNullOrEmpty(source) ? banner : banner + ConditionsReport.Separator + "__" + source + "__";
        }

        // For N.I.N.A.'s status line, which takes no markdown and appends its countdown to whatever it is given.
        // Hence the trailing dash: without it the countdown runs straight into the time and reads as a second one.
        // It carries a single trailing space because CoreUtil.Wait puts one more of its own before the countdown,
        // which together make the same "  —  " the rest of the message is spaced with.
        public static string StatusLabel(DateTime target, string source) {
            var text = "Waiting until " + target.ToString("HH:mm", CultureInfo.InvariantCulture);
            if (!string.IsNullOrEmpty(source)) {
                text += ConditionsReport.Separator + source;
            }
            return text + ConditionsReport.Separator.TrimEnd() + " ";
        }

        // The time being waited for, with the banner, then the conditions on their own at the interval set in the
        // options. A failure to send is logged and never disturbs the wait.
        private async Task Report(TimeSpan remaining, CancellationToken token) {
            var settings = runtime.Settings;
            if (!settings.NotificationsEnabled || remaining <= TimeSpan.Zero) {
                return;
            }

            await Send(Announcement(DateTime.Now + remaining, Source()), token);
            var lastReport = DateTime.UtcNow;
            while (!token.IsCancellationRequested) {
                await CoreUtil.Wait(ReportCheckInterval, token);
                if (WaitForClearForecast.DueForReport(lastReport, DateTime.UtcNow, runtime.Settings.NotifyIntervalSeconds)) {
                    lastReport = DateTime.UtcNow;
                    await Send(null, token);
                }
            }
        }

        // Checked this often so the configured interval is honoured as set rather than rounded up to it.
        public static readonly TimeSpan ReportCheckInterval = TimeSpan.FromSeconds(5);

        private async Task Send(string banner, CancellationToken token) {
            var settings = runtime.Settings;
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
            return $"Category: {Category}, Item: {nameof(WaitForTimeNotifying)}, Time: {Hours}:{Minutes}:{Seconds}h, Offset: {MinutesOffset}";
        }
    }
}
