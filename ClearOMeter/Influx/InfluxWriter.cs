using NINA.Core.Utility;
using NINA.Plugin.ClearOMeter.Settings;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace NINA.Plugin.ClearOMeter.Influx {

    public sealed record InfluxConnection(string Url, string Org, string Bucket, string Token) {

        public static InfluxConnection Create(bool enabled, string url, string org, string bucket, string token) {
            if (!enabled || string.IsNullOrWhiteSpace(bucket)
                || !Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var uri)
                || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)) {
                return null;
            }
            return new InfluxConnection(url.Trim().TrimEnd('/'), org?.Trim() ?? string.Empty, bucket.Trim(), token?.Trim() ?? string.Empty);
        }

        public static InfluxConnection From(ClearOMeterSettings settings) {
            return Create(settings.InfluxEnabled, settings.InfluxUrl, settings.InfluxOrg, settings.InfluxBucket, settings.InfluxToken);
        }

        public string WriteUrl {
            get {
                var query = new StringBuilder("?");
                if (Org.Length > 0) {
                    query.Append("org=").Append(Uri.EscapeDataString(Org)).Append('&');
                }
                query.Append("bucket=").Append(Uri.EscapeDataString(Bucket)).Append("&precision=ms");
                return Url + "/api/v2/write" + query;
            }
        }
    }

    public sealed record InfluxWriteResult(bool Ok, bool Retry, string Error) {
        public static readonly InfluxWriteResult Written = new InfluxWriteResult(true, false, null);

        public static InfluxWriteResult Failed(string error, bool retry) => new InfluxWriteResult(false, retry, error);
    }

    public class InfluxWriter : IDisposable {
        public const int MaxQueuedLines = 20000;
        public const int MaxBatchLines = 5000;
        public const int MaxErrorLength = 300;
        public static readonly TimeSpan FlushInterval = TimeSpan.FromSeconds(10);
        public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(20);
        public static readonly TimeSpan FirstRetryDelay = TimeSpan.FromSeconds(10);
        public static readonly TimeSpan MaxRetryDelay = TimeSpan.FromMinutes(5);
        public static readonly TimeSpan ShutdownFlushTimeout = TimeSpan.FromSeconds(3);

        private static readonly HttpClient SharedClient = new HttpClient(new SocketsHttpHandler {
            PooledConnectionLifetime = TimeSpan.FromMinutes(15)
        });

        private readonly Func<InfluxConnection> connection;
        private readonly HttpClient client;
        private readonly object gate = new object();
        private readonly List<string> queue = new List<string>();
        private readonly SemaphoreSlim flushGate = new SemaphoreSlim(1, 1);
        private readonly CancellationTokenSource loopCts = new CancellationTokenSource();
        private DateTime? lastWriteUtc;
        private DateTime lastErrorUtc;
        private string lastError;
        private int dropped;

        public InfluxWriter(Func<InfluxConnection> connection, HttpClient client = null, bool runLoop = true) {
            this.connection = connection;
            this.client = client ?? SharedClient;
            if (runLoop) {
                _ = Task.Run(() => Loop(loopCts.Token));
            }
        }

        public event EventHandler StatusChanged;

        public event EventHandler<IReadOnlyList<string>> Discarded;

        public int Queued {
            get {
                lock (gate) {
                    return queue.Count;
                }
            }
        }

        public int Dropped {
            get {
                lock (gate) {
                    return dropped;
                }
            }
        }

        public string Status {
            get {
                lock (gate) {
                    var queued = string.Format(CultureInfo.InvariantCulture, " · {0} queued", queue.Count);
                    if (dropped > 0) {
                        queued += string.Format(CultureInfo.InvariantCulture, " · {0} dropped", dropped);
                    }
                    if (lastError != null) {
                        return string.Format(CultureInfo.InvariantCulture, "{0:HH:mm:ss} {1}{2}", lastErrorUtc.ToLocalTime(), lastError, queued);
                    }
                    if (lastWriteUtc.HasValue) {
                        return string.Format(CultureInfo.InvariantCulture, "Last write {0:HH:mm:ss} OK{1}", lastWriteUtc.Value.ToLocalTime(), queued);
                    }
                    return "Nothing written yet" + queued;
                }
            }
        }

        public void Enqueue(IEnumerable<string> lines) {
            if (connection() == null) {
                return;
            }
            lock (gate) {
                foreach (var line in lines) {
                    if (!string.IsNullOrEmpty(line)) {
                        queue.Add(line);
                    }
                }
                TrimToCapacity();
            }
        }

        public async Task<InfluxWriteResult> WriteNow(IReadOnlyList<string> lines, CancellationToken token) {
            var target = connection();
            if (target == null) {
                return InfluxWriteResult.Failed("InfluxDB output is off or has no valid URL and bucket", retry: false);
            }
            var result = InfluxWriteResult.Written;
            for (var start = 0; start < lines.Count && result.Ok; start += MaxBatchLines) {
                var batch = new List<string>(lines.Skip(start).Take(MaxBatchLines));
                result = await Post(target, batch, token);
                Record(result);
            }
            return result;
        }

        public async Task<InfluxWriteResult> FlushAsync(CancellationToken token) {
            await flushGate.WaitAsync(token);
            try {
                InfluxWriteResult result = null;
                while (true) {
                    var target = connection();
                    List<string> batch;
                    lock (gate) {
                        if (target == null) {
                            batch = new List<string>(queue);
                            queue.Clear();
                        } else {
                            batch = queue.GetRange(0, Math.Min(queue.Count, MaxBatchLines));
                            queue.RemoveRange(0, batch.Count);
                        }
                    }
                    if (target == null) {
                        Discard(batch);
                        return result;
                    }
                    if (batch.Count == 0) {
                        return result;
                    }

                    try {
                        result = await Post(target, batch, token);
                    } catch (OperationCanceledException) {
                        lock (gate) {
                            queue.InsertRange(0, batch);
                            TrimToCapacity();
                        }
                        throw;
                    }
                    Record(result);
                    if (result.Ok) {
                        continue;
                    }
                    lock (gate) {
                        if (result.Retry) {
                            queue.InsertRange(0, batch);
                            TrimToCapacity();
                        } else {
                            dropped += batch.Count;
                        }
                    }
                    if (!result.Retry) {
                        Discard(batch);
                    }
                    return result;
                }
            } finally {
                flushGate.Release();
            }
        }

        public static string Describe(HttpStatusCode status, string body) {
            var detail = (body ?? string.Empty).Trim();
            if (detail.Length > MaxErrorLength) {
                detail = detail.Substring(0, MaxErrorLength) + "…";
            }
            var answer = string.Format(CultureInfo.InvariantCulture, "InfluxDB answered {0} {1}", (int)status, status);
            return detail.Length == 0 ? answer : $"{answer}: {detail}";
        }

        private async Task<InfluxWriteResult> Post(InfluxConnection target, IReadOnlyList<string> lines, CancellationToken token) {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(RequestTimeout);
            try {
                using var request = new HttpRequestMessage(HttpMethod.Post, target.WriteUrl) {
                    Content = new StringContent(string.Join("\n", lines), Encoding.UTF8, "text/plain")
                };
                if (target.Token.Length > 0) {
                    request.Headers.Authorization = new AuthenticationHeaderValue("Token", target.Token);
                }
                using var response = await client.SendAsync(request, timeout.Token);
                if (response.IsSuccessStatusCode) {
                    return InfluxWriteResult.Written;
                }
                var status = (int)response.StatusCode;
                var body = await response.Content.ReadAsStringAsync(timeout.Token);
                return InfluxWriteResult.Failed(Describe(response.StatusCode, body), retry: status == 429 || status >= 500);
            } catch (OperationCanceledException) when (!token.IsCancellationRequested) {
                return InfluxWriteResult.Failed($"InfluxDB did not answer within {RequestTimeout.TotalSeconds:0}s", retry: true);
            } catch (HttpRequestException ex) {
                return InfluxWriteResult.Failed(ex.Message, retry: true);
            } catch (Exception ex) when (ex is not OperationCanceledException) {
                return InfluxWriteResult.Failed(ex.Message, retry: false);
            }
        }

        private void Record(InfluxWriteResult result) {
            lock (gate) {
                if (result.Ok) {
                    if (lastError != null) {
                        Logger.Info("Clear-O-Meter: InfluxDB writes are going through again");
                    }
                    lastWriteUtc = DateTime.UtcNow;
                    lastError = null;
                } else {
                    if (result.Error != lastError) {
                        Logger.Warning($"Clear-O-Meter: InfluxDB write failed: {result.Error}");
                    }
                    lastError = result.Error;
                    lastErrorUtc = DateTime.UtcNow;
                }
            }
            StatusChanged?.Invoke(this, EventArgs.Empty);
        }

        private void TrimToCapacity() {
            var excess = queue.Count - MaxQueuedLines;
            if (excess > 0) {
                queue.RemoveRange(0, excess);
                dropped += excess;
            }
        }

        private void Discard(IReadOnlyList<string> lines) {
            if (lines.Count > 0) {
                Discarded?.Invoke(this, lines);
            }
        }

        private async Task Loop(CancellationToken token) {
            var delay = FlushInterval;
            var retryDelay = FirstRetryDelay;
            while (!token.IsCancellationRequested) {
                try {
                    await Task.Delay(delay, token);
                    var result = await FlushAsync(token);
                    if (result != null && !result.Ok && result.Retry) {
                        delay = retryDelay;
                        retryDelay = TimeSpan.FromTicks(Math.Min(MaxRetryDelay.Ticks, retryDelay.Ticks * 2));
                    } else {
                        delay = FlushInterval;
                        retryDelay = FirstRetryDelay;
                    }
                } catch (OperationCanceledException) when (token.IsCancellationRequested) {
                    return;
                } catch (Exception ex) {
                    Logger.Error("Clear-O-Meter: the InfluxDB writer failed", ex);
                    delay = FlushInterval;
                }
            }
        }

        public void Dispose() {
            loopCts.Cancel();
            var pending = Queued;
            try {
                using var timeout = new CancellationTokenSource(ShutdownFlushTimeout);
                Task.Run(() => FlushAsync(timeout.Token)).GetAwaiter().GetResult();
            } catch (OperationCanceledException) {
                Logger.Warning($"Clear-O-Meter: up to {pending} InfluxDB lines were not written before shutdown");
            } catch (Exception ex) {
                Logger.Error("Clear-O-Meter: the final InfluxDB flush failed", ex);
            }
        }
    }
}
