using NINA.Core.Utility;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace NINA.Plugin.ClearOMeter.Notifications {

    public enum NotificationChannel {
        Discord,
        Telegram
    }

    public sealed class NotificationResult {
        public bool Sent { get; init; }
        public string Error { get; init; }

        public static NotificationResult Ok() => new NotificationResult { Sent = true };

        public static NotificationResult Failed(string error) => new NotificationResult { Sent = false, Error = error };
    }

    // Sends through the user's existing Ground Station configuration instead of asking for webhook URLs again.
    //
    // Ground Station (3.0.0.117) exposes no API for other plugins - no message broker subscription, no exported
    // service - so its senders are called by reflection. They are public types with public send methods that read
    // Ground Station's own settings, so the user configures Discord once, in Ground Station, and this follows it.
    //
    // Reflection against another plugin is version-fragile by nature, so every lookup is defensive: a missing plugin,
    // type or method is reported as an ordinary "not available" rather than throwing, and the sequence item validates
    // on it. Plugins load into separate AssemblyLoadContexts, but AppDomain.CurrentDomain.GetAssemblies() lists
    // assemblies from all of them, which is what makes this possible at all.
    public class GroundStationNotifier {
        public const string AssemblyName = "DaleGhent.NINA.GroundStation";
        private const string DiscordType = "DaleGhent.NINA.GroundStation.DiscordWebhook.DiscordWebhookCommon";
        private const string DiscordMethod = "SendDiscordWebhook";
        private const string TelegramType = "DaleGhent.NINA.GroundStation.Telegram.TelegramCommon";
        private const string TelegramMethod = "SendTelegram";

        private readonly object lockObj = new object();
        private Assembly groundStation;
        private bool looked;

        public virtual bool IsInstalled => Find() != null;

        public string Version => Find()?.GetName().Version?.ToString() ?? string.Empty;

        public string Status {
            get {
                var assembly = Find();
                if (assembly == null) {
                    return "Ground Station not found - install and configure it to send notifications";
                }
                var missing = AllChannels.Where(c => !Supports(c)).ToList();
                return missing.Count == 0
                    ? $"Ground Station {Version} found"
                    : $"Ground Station {Version} found, but {string.Join(", ", missing)} could not be reached (plugin changed?)";
            }
        }

        public static IReadOnlyList<NotificationChannel> AllChannels { get; } =
            Enum.GetValues(typeof(NotificationChannel)).Cast<NotificationChannel>().ToList();

        public virtual bool Supports(NotificationChannel channel) {
            return ResolveMethod(channel) != null;
        }

        public virtual async Task<NotificationResult> Send(NotificationChannel channel, string message, CancellationToken token) {
            if (string.IsNullOrWhiteSpace(message)) {
                return NotificationResult.Failed("Nothing to send");
            }
            var method = ResolveMethod(channel);
            if (method == null) {
                return NotificationResult.Failed(IsInstalled
                    ? $"Ground Station does not expose {channel} in this version"
                    : "Ground Station is not installed");
            }
            try {
                var target = method.IsStatic ? null : Activator.CreateInstance(method.DeclaringType);
                var arguments = channel == NotificationChannel.Telegram
                    ? new object[] { RemoveMarkdown(message), false, token } // GroundStation sends messages to Telegram in plain text, ie no Markdown
                    : new object[] { message, false };
                if (method.Invoke(target, arguments) is Task task) {
                    await task;
                }
                return NotificationResult.Ok();
            } catch (TargetInvocationException ex) {
                Logger.Error($"Clear-O-Meter: sending to {channel} failed", ex.InnerException ?? ex);
                return NotificationResult.Failed((ex.InnerException ?? ex).Message);
            } catch (Exception ex) {
                Logger.Error($"Clear-O-Meter: sending to {channel} failed", ex);
                return NotificationResult.Failed(ex.Message);
            }
        }

        private string RemoveMarkdown(string text) {
            if (string.IsNullOrWhiteSpace(text)) return text;

            text = Regex.Replace(text, @"```(.*?)```", "$1", RegexOptions.Singleline);
            text = Regex.Replace(text, @"`([^`]+)`", "$1");
            text = Regex.Replace(text, @"(\*\*|__)(.*?)\1", "$2");
            text = Regex.Replace(text, @"(\*|_)(.*?)\1", "$2");
            text = Regex.Replace(text, @"\[([^\]]+)\]\([^\)]+\)", "$1");
            text = Regex.Replace(text, @"~~(.*?)~~", "$1");

            return text;
        }

        private MethodInfo ResolveMethod(NotificationChannel channel) {
            var assembly = Find();
            if (assembly == null) {
                return null;
            }
            try {
                switch (channel) {
                    case NotificationChannel.Discord:
                        return assembly.GetType(DiscordType)?
                            .GetMethod(DiscordMethod, new[] { typeof(string), typeof(bool) });
                    case NotificationChannel.Telegram:
                        return assembly.GetType(TelegramType)?
                            .GetMethod(TelegramMethod, new[] { typeof(string), typeof(bool), typeof(CancellationToken) });
                    default:
                        return null;
                }
            } catch (Exception ex) {
                Logger.Warning($"Clear-O-Meter: resolving the Ground Station {channel} sender failed: {ex.Message}");
                return null;
            }
        }

        private Assembly Find() {
            lock (lockObj) {
                // Ground Station may load after this plugin, so a failed lookup is retried until it is found.
                if (groundStation == null) {
                    groundStation = AppDomain.CurrentDomain.GetAssemblies()
                        .FirstOrDefault(a => string.Equals(a.GetName().Name, AssemblyName, StringComparison.OrdinalIgnoreCase));
                    looked = true;
                }
                return groundStation;
            }
        }

        public bool HasLooked => looked;
    }
}
