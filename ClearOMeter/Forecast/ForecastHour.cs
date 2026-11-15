using System;
using System.Collections.Generic;

namespace NINA.Plugin.ClearOMeter.Forecast {

    public sealed class ForecastHour {

        public ForecastHour(DateTime startUtc, double? cloudCover, double? precipitationProbability,
                double? cloudCoverLow = null, double? cloudCoverMid = null, double? cloudCoverHigh = null) {
            StartUtc = DateTime.SpecifyKind(startUtc, DateTimeKind.Utc);
            CloudCover = cloudCover;
            PrecipitationProbability = precipitationProbability;
            CloudCoverLow = cloudCoverLow;
            CloudCoverMid = cloudCoverMid;
            CloudCoverHigh = cloudCoverHigh;
        }

        public DateTime StartUtc { get; }
        public DateTime EndUtc => StartUtc.AddHours(1);
        public double? CloudCover { get; }
        public double? PrecipitationProbability { get; }

        // The model serves total cloud cover and three layers separately, and they do not always agree: MeteoSwiss
        // ICON has been observed reporting 47% total with all three layers at zero. Which one is used is a setting.
        public double? CloudCoverLow { get; }
        public double? CloudCoverMid { get; }
        public double? CloudCoverHigh { get; }
        public bool HasLayers => CloudCoverLow.HasValue || CloudCoverMid.HasValue || CloudCoverHigh.HasValue;
        public bool HasCloud => CloudCover.HasValue;

        public bool Contains(DateTime utc) {
            return utc >= StartUtc && utc < EndUtc;
        }
    }

    public sealed class ForecastSnapshot {

        private ForecastSnapshot(DateTime fetchedUtc, string modelId, double latitude, double longitude, IReadOnlyList<ForecastHour> hours, string error) {
            FetchedUtc = fetchedUtc;
            ModelId = modelId;
            Latitude = latitude;
            Longitude = longitude;
            Hours = hours;
            Error = error;
        }

        public static ForecastSnapshot Success(DateTime fetchedUtc, string modelId, double latitude, double longitude, IReadOnlyList<ForecastHour> hours) {
            return new ForecastSnapshot(fetchedUtc, modelId, latitude, longitude, hours, null);
        }

        public static ForecastSnapshot Failure(DateTime fetchedUtc, string modelId, double latitude, double longitude, string error) {
            return new ForecastSnapshot(fetchedUtc, modelId, latitude, longitude, Array.Empty<ForecastHour>(), error);
        }

        public DateTime FetchedUtc { get; }
        public string ModelId { get; }
        public double Latitude { get; }
        public double Longitude { get; }
        public IReadOnlyList<ForecastHour> Hours { get; }
        public string Error { get; }
        public bool IsValid => Error == null;

        public DateTime CoverageEndUtc => Hours.Count == 0 ? DateTime.MinValue : Hours[Hours.Count - 1].EndUtc;
        public DateTime CoverageStartUtc => Hours.Count == 0 ? DateTime.MaxValue : Hours[0].StartUtc;

        public ForecastHour HourAt(DateTime utc) {
            foreach (var hour in Hours) {
                if (hour.Contains(utc)) {
                    return hour;
                }
            }
            return null;
        }
    }
}
