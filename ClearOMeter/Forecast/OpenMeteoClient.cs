using Newtonsoft.Json.Linq;
using NINA.Core.Utility.Http;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;

namespace NINA.Plugin.ClearOMeter.Forecast {

    public class OpenMeteoClient {
        public const string ApiUrl = "https://api.open-meteo.com/v1/forecast";
        public const int MaxForecastDays = 8;
        public const int MaxPastDays = 92;
        public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(20);

        public virtual async Task<IReadOnlyList<ForecastHour>> Fetch(ForecastModel model, double latitude, double longitude, int forecastDays, int pastDays, CancellationToken token) {
            var url = BuildUrl(model, latitude, longitude, forecastDays, pastDays);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(RequestTimeout);
            string body;
            try {
                body = await new HttpGetRequest(url, true).Request(timeout.Token);
            } catch (OperationCanceledException) when (!token.IsCancellationRequested) {
                throw new TimeoutException($"Open-Meteo request timed out after {RequestTimeout.TotalSeconds:0}s");
            }
            return Parse(body);
        }

        // ICON-CH1 alone only reaches ~33h and returns nulls beyond; the seamless model blends in CH2 (~120h).
        // Times are requested as unix timestamps so the slots are unambiguous UTC regardless of the site's time zone.
        // precipitation_probability is only requested from models that actually serve it (see ForecastModel).
        public static string BuildUrl(ForecastModel model, double latitude, double longitude, int forecastDays, int pastDays) {
            var hourly = model.SupportsPrecipitationProbability
                ? "cloud_cover,cloud_cover_low,cloud_cover_mid,cloud_cover_high,precipitation_probability"
                : "cloud_cover,cloud_cover_low,cloud_cover_mid,cloud_cover_high";
            return string.Format(CultureInfo.InvariantCulture,
                "{0}?latitude={1:0.####}&longitude={2:0.####}&hourly={3}&models={4}&forecast_days={5}&past_days={6}&timeformat=unixtime&timezone=GMT",
                ApiUrl, latitude, longitude, hourly, model.Id,
                Math.Clamp(forecastDays, 1, MaxForecastDays),
                Math.Clamp(pastDays, 0, MaxPastDays));
        }

        // Mirrors the prototype's auto-scaling (min 3, +1 day headroom, max 8), sized to the end of the needed horizon.
        public static int ForecastDaysFor(TimeSpan horizonFromNow) {
            var hours = Math.Max(0, (int)Math.Ceiling(horizonFromNow.TotalHours));
            return Math.Min(MaxForecastDays, Math.Max(3, (hours / 24) + 2));
        }

        private static double? Value(JArray array, int index) {
            return array != null && index < array.Count ? array[index].Value<double?>() : null;
        }

        public static IReadOnlyList<ForecastHour> Parse(string body) {
            if (string.IsNullOrWhiteSpace(body)) {
                throw new FormatException("Empty response from Open-Meteo");
            }
            var root = JObject.Parse(body);
            if (root.Value<bool?>("error") == true) {
                throw new FormatException($"Open-Meteo error: {root.Value<string>("reason")}");
            }
            var hourly = root["hourly"] as JObject ?? throw new FormatException("Open-Meteo response has no 'hourly' block");
            var time = hourly["time"] as JArray ?? throw new FormatException("Open-Meteo response has no 'hourly.time'");
            var cloud = hourly["cloud_cover"] as JArray ?? throw new FormatException("Open-Meteo response has no 'hourly.cloud_cover'");
            var precip = hourly["precipitation_probability"] as JArray;
            var low = hourly["cloud_cover_low"] as JArray;
            var mid = hourly["cloud_cover_mid"] as JArray;
            var high = hourly["cloud_cover_high"] as JArray;
            if (cloud.Count != time.Count || (precip != null && precip.Count != time.Count)) {
                throw new FormatException("Open-Meteo hourly arrays have mismatched lengths");
            }

            var precipitationByHourEnd = new Dictionary<DateTime, double?>();
            if (precip != null) {
                for (var i = 0; i < time.Count; i++) {
                    precipitationByHourEnd[DateTimeOffset.FromUnixTimeSeconds(time[i].Value<long>()).UtcDateTime] = precip[i].Value<double?>();
                }
            }

            var hours = new List<ForecastHour>(time.Count);
            for (var i = 0; i < time.Count; i++) {
                var start = DateTimeOffset.FromUnixTimeSeconds(time[i].Value<long>()).UtcDateTime;
                precipitationByHourEnd.TryGetValue(start.AddHours(1), out var precipitation);
                hours.Add(new ForecastHour(start, cloud[i].Value<double?>(), precipitation,
                    Value(low, i), Value(mid, i), Value(high, i)));
            }
            hours.Sort((a, b) => a.StartUtc.CompareTo(b.StartUtc));
            return hours;
        }
    }
}
