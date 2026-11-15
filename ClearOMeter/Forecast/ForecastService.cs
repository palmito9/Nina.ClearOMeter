using NINA.Core.Utility;
using NINA.Plugin.ClearOMeter.Settings;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace NINA.Plugin.ClearOMeter.Forecast {

    public class ForecastService {
        public static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(15);
        public static readonly TimeSpan FailureRetryDelay = TimeSpan.FromMinutes(1);
        public const int NearTermPastDays = 1;

        private readonly OpenMeteoClient client;
        private readonly SemaphoreSlim gate = new SemaphoreSlim(1, 1);
        private ForecastSnapshot latest;
        private int latestForecastDays;

        public ForecastService(OpenMeteoClient client) {
            this.client = client;
        }

        public ForecastSnapshot Latest => latest;

        private bool isFetching;

        // True while a request is in flight, so the options page can show that a model change is being fetched.
        public bool IsFetching {
            get => isFetching;
            private set {
                if (isFetching != value) {
                    isFetching = value;
                    FetchingChanged?.Invoke(this, EventArgs.Empty);
                }
            }
        }

        public event EventHandler<ForecastSnapshot> Updated;
        public event EventHandler FetchingChanged;

        // Returns a cached snapshot when it is recent, for the same site and covers 'horizonEndUtc'; fetches otherwise.
        // Never throws for network/parse failures: a failed fetch yields a snapshot with Error set (fail closed downstream).
        public async Task<ForecastSnapshot> Get(ForecastModel model, SiteLocation site, DateTime horizonEndUtc, CancellationToken token) {
            await gate.WaitAsync(token);
            try {
                var now = DateTime.UtcNow;
                var cached = latest;
                if (cached != null && SameSite(cached, site) && cached.ModelId == model.Id) {
                    var age = now - cached.FetchedUtc;
                    if (!cached.IsValid && age < FailureRetryDelay) {
                        return cached;
                    }
                    // Kept when it reaches the horizon asked for, and also when the last fetch already asked for
                    // as many days as this call needs: a model that returns fewer days than requested would
                    // otherwise miss the cache on every call and refetch on every tick, for data it does not have.
                    if (cached.IsValid && age < MaxAge
                        && (cached.CoverageEndUtc >= horizonEndUtc
                            || latestForecastDays >= OpenMeteoClient.ForecastDaysFor(horizonEndUtc - now))) {
                        return cached;
                    }
                }

                var forecastDays = OpenMeteoClient.ForecastDaysFor(horizonEndUtc - now);
                ForecastSnapshot snapshot;
                IsFetching = true;
                try {
                    var hours = await client.Fetch(model, site.Latitude, site.Longitude, forecastDays, NearTermPastDays, token);
                    snapshot = ForecastSnapshot.Success(now, model.Id, site.Latitude, site.Longitude, hours);
                } catch (OperationCanceledException) when (token.IsCancellationRequested) {
                    throw;
                } catch (Exception ex) {
                    Logger.Warning($"Clear-O-Meter: Open-Meteo forecast fetch failed: {ex.Message}");
                    snapshot = ForecastSnapshot.Failure(now, model.Id, site.Latitude, site.Longitude, ex.Message);
                } finally {
                    IsFetching = false;
                }
                latest = snapshot;
                latestForecastDays = forecastDays;
                Updated?.Invoke(this, snapshot);
                return snapshot;
            } finally {
                gate.Release();
            }
        }

        public async Task<IReadOnlyList<ForecastHour>> FetchPast(ForecastModel model, double latitude, double longitude, int pastDays, CancellationToken token) {
            IsFetching = true;
            try {
                return await client.Fetch(model, latitude, longitude, 1, pastDays, token);
            } finally {
                IsFetching = false;
            }
        }

        private static bool SameSite(ForecastSnapshot snapshot, SiteLocation site) {
            return Math.Abs(snapshot.Latitude - site.Latitude) < 1e-4 && Math.Abs(snapshot.Longitude - site.Longitude) < 1e-4;
        }
    }
}
