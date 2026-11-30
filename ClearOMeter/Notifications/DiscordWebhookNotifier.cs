using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NINA.Core.Utility;
using System;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace NINA.Plugin.ClearOMeter.Notifications {

    public enum NotificationChannel {
        Discord
    }

    public sealed class NotificationResult {
        public bool Sent { get; init; }
        public string Error { get; init; }

        public static NotificationResult Ok() => new NotificationResult { Sent = true };

        public static NotificationResult Failed(string error) => new NotificationResult { Sent = false, Error = error };
    }

    public class DiscordWebhookNotifier {
        public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(20);
        public const int MaxErrorLength = 300;

        private static readonly HttpClient SharedClient = new HttpClient(new SocketsHttpHandler {
            PooledConnectionLifetime = TimeSpan.FromMinutes(15)
        });

        private readonly Func<string> webhookUrl;
        private readonly HttpClient client;

        public DiscordWebhookNotifier(Func<string> webhookUrl, HttpClient client = null) {
            this.webhookUrl = webhookUrl;
            this.client = client ?? SharedClient;
        }

        public virtual bool IsConfigured => IsWebhookUrl(webhookUrl());

        public string Status {
            get {
                var url = webhookUrl();
                if (string.IsNullOrWhiteSpace(url)) {
                    return "No Discord webhook URL set";
                }
                return IsWebhookUrl(url)
                    ? "Discord webhook set"
                    : "Not a Discord webhook URL - it starts with https://discord.com/api/webhooks/";
            }
        }

        public virtual async Task<NotificationResult> Send(NotificationChannel channel, string message, CancellationToken token) {
            if (string.IsNullOrWhiteSpace(message)) {
                return NotificationResult.Failed("Nothing to send");
            }
            var url = webhookUrl();
            if (!IsWebhookUrl(url)) {
                return NotificationResult.Failed(string.IsNullOrWhiteSpace(url)
                    ? "No Discord webhook URL is set"
                    : "The Discord webhook URL is not valid");
            }

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(RequestTimeout);
            try {
                using var content = new StringContent(Payload(message), Encoding.UTF8, "application/json");
                using var response = await client.PostAsync(url.Trim(), content, timeout.Token);
                if (response.IsSuccessStatusCode) {
                    return NotificationResult.Ok();
                }
                var error = Describe(response.StatusCode, await response.Content.ReadAsStringAsync(timeout.Token));
                Logger.Error($"Clear-O-Meter: sending to {channel} failed: {error}");
                return NotificationResult.Failed(error);
            } catch (OperationCanceledException) when (!token.IsCancellationRequested) {
                Logger.Error($"Clear-O-Meter: sending to {channel} timed out after {RequestTimeout.TotalSeconds:0}s");
                return NotificationResult.Failed($"Discord did not answer within {RequestTimeout.TotalSeconds:0}s");
            } catch (Exception ex) when (ex is not OperationCanceledException) {
                Logger.Error($"Clear-O-Meter: sending to {channel} failed", ex);
                return NotificationResult.Failed(ex.Message);
            }
        }

        public static string Payload(string message) {
            return new JObject { ["content"] = message }.ToString(Formatting.None);
        }

        public static bool IsWebhookUrl(string url) {
            if (!Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps) {
                return false;
            }
            var host = uri.Host.ToLowerInvariant();
            var discord = host == "discord.com" || host == "discordapp.com"
                || host.EndsWith(".discord.com", StringComparison.Ordinal) || host.EndsWith(".discordapp.com", StringComparison.Ordinal);
            return discord
                && uri.AbsolutePath.StartsWith("/api/", StringComparison.OrdinalIgnoreCase)
                && uri.AbsolutePath.Contains("/webhooks/", StringComparison.OrdinalIgnoreCase);
        }

        public static string Describe(HttpStatusCode status, string body) {
            var detail = (body ?? string.Empty).Trim();
            if (detail.Length > MaxErrorLength) {
                detail = detail.Substring(0, MaxErrorLength) + "…";
            }
            var answer = $"Discord answered {(int)status} {status}";
            return detail.Length == 0 ? answer : $"{answer}: {detail}";
        }
    }
}
