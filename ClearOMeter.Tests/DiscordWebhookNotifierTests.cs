using NINA.Plugin.ClearOMeter.Notifications;
using NINA.Plugin.ClearOMeter.Settings;
using NUnit.Framework;
using System.Net;
using System.Text.Json;

namespace ClearOMeter.Tests {

    [TestFixture]
    public class DiscordWebhookNotifierTests {
        private const string Webhook = "https://discord.com/api/webhooks/123456789012345678/abcDEF_ghi-JKL";

        private sealed class StubHandler : HttpMessageHandler {
            private readonly HttpStatusCode status;
            private readonly string body;

            public StubHandler(HttpStatusCode status, string body = "") {
                this.status = status;
                this.body = body;
            }

            public HttpRequestMessage Request { get; private set; }
            public string Content { get; private set; }

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) {
                cancellationToken.ThrowIfCancellationRequested();
                Request = request;
                Content = await request.Content.ReadAsStringAsync(cancellationToken);
                return new HttpResponseMessage(status) { Content = new StringContent(body) };
            }
        }

        private static (DiscordWebhookNotifier notifier, StubHandler handler) Notifier(string url, HttpStatusCode status, string body = "") {
            var handler = new StubHandler(status, body);
            return (new DiscordWebhookNotifier(() => url, new HttpClient(handler)), handler);
        }

        private static string ContentOf(string json) {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.GetProperty("content").GetString();
        }

        [TestCase("https://discord.com/api/webhooks/1/abc", true)]
        [TestCase("https://discordapp.com/api/webhooks/1/abc", true)]
        [TestCase("https://ptb.discord.com/api/webhooks/1/abc", true)]
        [TestCase("https://canary.discord.com/api/v10/webhooks/1/abc", true)]
        [TestCase("  https://discord.com/api/webhooks/1/abc  ", true)]
        [TestCase("http://discord.com/api/webhooks/1/abc", false)]
        [TestCase("https://example.com/api/webhooks/1/abc", false)]
        [TestCase("https://discord.com.example.com/api/webhooks/1/abc", false)]
        [TestCase("https://notdiscord.com/api/webhooks/1/abc", false)]
        [TestCase("https://discord.com/channels/1/2", false)]
        [TestCase("discord.com/api/webhooks/1/abc", false)]
        [TestCase("", false)]
        [TestCase(null, false)]
        public void IsWebhookUrl(string url, bool expected) {
            Assert.That(DiscordWebhookNotifier.IsWebhookUrl(url), Is.EqualTo(expected));
        }

        [Test]
        public void Payload_CarriesTheMessageVerbatim() {
            var message = "☁️ ` ▁▂▃▇`\n🕐 `20:00` \"quoted\" \\ back";
            Assert.That(ContentOf(DiscordWebhookNotifier.Payload(message)), Is.EqualTo(message));
        }

        [Test]
        public async Task Send_PostsTheMessageAsJsonToTheWebhook() {
            var (notifier, handler) = Notifier(Webhook, HttpStatusCode.NoContent);
            var result = await notifier.Send(NotificationChannel.Discord, "hello", CancellationToken.None);
            Assert.That(result.Sent, Is.True);
            Assert.That(handler.Request.Method, Is.EqualTo(HttpMethod.Post));
            Assert.That(handler.Request.RequestUri.AbsoluteUri, Is.EqualTo(Webhook));
            Assert.That(handler.Request.Content.Headers.ContentType.MediaType, Is.EqualTo("application/json"));
            Assert.That(ContentOf(handler.Content), Is.EqualTo("hello"));
        }

        [Test]
        public async Task Send_ReportsDiscordsAnswer() {
            var (notifier, _) = Notifier(Webhook, HttpStatusCode.NotFound, "{\"message\": \"Unknown Webhook\", \"code\": 10015}");
            var result = await notifier.Send(NotificationChannel.Discord, "hello", CancellationToken.None);
            Assert.That(result.Sent, Is.False);
            Assert.That(result.Error, Does.Contain("404").And.Contain("Unknown Webhook"));
        }

        [TestCase("", "No Discord webhook URL is set")]
        [TestCase("https://example.com/hook", "The Discord webhook URL is not valid")]
        public async Task Send_WithoutAValidWebhookNeverTouchesTheNetwork(string url, string error) {
            var (notifier, handler) = Notifier(url, HttpStatusCode.NoContent);
            var result = await notifier.Send(NotificationChannel.Discord, "hello", CancellationToken.None);
            Assert.That(result.Sent, Is.False);
            Assert.That(result.Error, Is.EqualTo(error));
            Assert.That(handler.Request, Is.Null);
            Assert.That(notifier.IsConfigured, Is.False);
        }

        [Test]
        public async Task Send_BlankMessageIsNotSent() {
            var (notifier, handler) = Notifier(Webhook, HttpStatusCode.NoContent);
            var result = await notifier.Send(NotificationChannel.Discord, "  ", CancellationToken.None);
            Assert.That(result.Sent, Is.False);
            Assert.That(handler.Request, Is.Null);
        }

        [Test]
        public void Send_CancelledByTheCallerIsACancellationNotAFailure() {
            var (notifier, _) = Notifier(Webhook, HttpStatusCode.NoContent);
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            Assert.CatchAsync<OperationCanceledException>(() => notifier.Send(NotificationChannel.Discord, "hello", cancelled.Token));
        }

        [Test]
        public void Status_SaysWhatIsMissing() {
            Assert.That(new DiscordWebhookNotifier(() => "").Status, Is.EqualTo("No Discord webhook URL set"));
            Assert.That(new DiscordWebhookNotifier(() => Webhook).Status, Is.EqualTo("Discord webhook set"));
            Assert.That(new DiscordWebhookNotifier(() => "https://example.com/hook").Status, Does.StartWith("Not a Discord webhook URL"));
        }
    }

    [TestFixture]
    public class SecretTests {

        [Test]
        public void Protect_RoundTripsWithoutStoringThePlainText() {
            const string webhook = "https://discord.com/api/webhooks/123/secret-token";
            var stored = Secret.Protect(webhook);
            Assert.That(stored, Does.Not.Contain("discord").And.Not.Contain("secret-token"));
            Assert.That(Secret.Unprotect(stored), Is.EqualTo(webhook));
        }

        [Test]
        public void Empty_StaysEmpty() {
            Assert.That(Secret.Protect(null), Is.Empty);
            Assert.That(Secret.Protect(string.Empty), Is.Empty);
            Assert.That(Secret.Unprotect(null), Is.Empty);
            Assert.That(Secret.Unprotect(string.Empty), Is.Empty);
        }

        [TestCase("not base64 at all")]
        [TestCase("AQID")]
        public void Undecryptable_ReadsAsEmpty(string stored) {
            Assert.That(Secret.Unprotect(stored), Is.Empty);
        }
    }
}
