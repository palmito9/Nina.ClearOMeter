using NINA.Plugin.ClearOMeter.Forecast;
using NINA.Plugin.ClearOMeter.Sky;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace NINA.Plugin.ClearOMeter.Influx {

    public static class InfluxPoints {
        public const string DefaultEventsMeasurement = "events";
        public const string ForecastMeasurement = "clearometer_forecast";
        public const string SkyMeasurement = "clearometer_sky";
        public const string HourMeasurement = "clearometer_hour";
        public const string CalibrationMeasurement = "clearometer_calibration";

        public static string Hour(SkyHistoryRecord record, string profileName, string hostName) {
            return new LinePoint(HourMeasurement)
                .Tag("profile_name", profileName)
                .Tag("host_name", hostName)
                .Field("sky_temp", record.Sky)
                .Field("ambient", record.Ambient)
                .Field("humidity", record.Humidity)
                .Field("samples", (long)record.SampleCount)
                .Field("sun_altitude", record.SunAltitude)
                .Field("night", record.IsNight)
                .Field("model", record.Model)
                .Field("cloud", record.CloudTotal)
                .Field("cloud_low", record.CloudLow)
                .Field("cloud_mid", record.CloudMid)
                .Field("cloud_high", record.CloudHigh)
                .Field("model_cloud", record.ModelCloudCover)
                .Field("labelled", record.LabelResolved)
                .ToLine(record.HourStartUtc);
        }

        public static string Calibration(SkyCalibrationResult calibration, SkyCalibrationQuality quality,
                string profileName, string hostName, DateTime utc) {
            if (calibration == null) {
                return null;
            }
            var point = new LinePoint(CalibrationMeasurement)
                .Tag("profile_name", profileName)
                .Tag("host_name", hostName)
                .Field("valid", calibration.IsValid)
                .Field("status", calibration.Status)
                .Field("clear_samples", (long)calibration.ClearSamples)
                .Field("overcast_samples", (long)calibration.OvercastSamples)
                .Field("clear_baseline", calibration.ClearIntercept)
                .Field("overcast_baseline", calibration.OvercastIntercept);
            if (calibration.Bands != null) {
                foreach (var band in calibration.Bands.OrderBy(b => b.Key)) {
                    var prefix = BandName(band.Key);
                    point.Field(prefix + "_clear", band.Value.Clear.Level)
                        .Field(prefix + "_overcast", band.Value.OvercastLevel)
                        .Field(prefix + "_excess", band.Value.OvercastExcess);
                }
            }
            if (quality != null) {
                point.Field("verdict", quality.Verdict.ToString())
                    .Field("accuracy", quality.Accuracy)
                    .Field("tested_hours", (long)quality.TestedHours)
                    .Field("separation", quality.Separation)
                    .Field("separation_to_noise", quality.SeparationToNoise)
                    .Field("clear_spread", quality.ClearSpread)
                    .Field("overcast_spread", quality.OvercastSpread);
            }
            return point.ToLine(utc);
        }

        private static string BandName(SunBand band) {
            return band switch {
                SunBand.Night => "night",
                SunBand.Twilight => "twilight",
                SunBand.LowSun => "low_sun",
                _ => "high_sun"
            };
        }

        public static string Sky(SkyEvaluation evaluation, string source, string profileName, string hostName) {
            return new LinePoint(SkyMeasurement)
                .Tag("profile_name", profileName)
                .Tag("host_name", hostName)
                .Field("state", evaluation.State.ToString())
                .Field("percent", evaluation.LivePercent)
                .Field("excess", evaluation.LiveExcess)
                .Field("sky_temp", evaluation.SkyTemperature)
                .Field("ambient", evaluation.Ambient)
                .Field("humidity", evaluation.Humidity)
                .Field("forecast_state", evaluation.ForecastState.ToString())
                .Field("source", source)
                .Field("issue", string.IsNullOrEmpty(evaluation.Issue) ? null : evaluation.Issue)
                .ToLine(evaluation.Utc);
        }

        public static string SkyStateChanged(string eventsMeasurement, SkyEvaluation evaluation, string profileName, string hostName) {
            var text = $"Sky {evaluation.Previous} → {evaluation.State}";
            if (!string.IsNullOrEmpty(evaluation.Reason)) {
                text += $" ({evaluation.Reason})";
            }
            return new LinePoint(eventsMeasurement)
                .Tag("name", "clearometer_sky_state")
                .Tag("profile_name", profileName)
                .Tag("host_name", hostName)
                .Field("title", $"Sky {evaluation.State}")
                .Field("text", text)
                .ToLine(evaluation.Utc);
        }

        public static string ClearPeriod(string eventsMeasurement, DateTime startUtc, DateTime endUtc, string profileName, string hostName) {
            var length = endUtc - startUtc;
            return new LinePoint(eventsMeasurement)
                .Tag("name", "clearometer_clear_period")
                .Tag("profile_name", profileName)
                .Tag("host_name", hostName)
                .Field("title", "Clear")
                .Field("text", string.Format(CultureInfo.InvariantCulture, "Clear for {0}h {1:00}m", (int)length.TotalHours, length.Minutes))
                .Field("timeEnd", LineProtocol.UnixMilliseconds(endUtc))
                .ToLine(startUtc);
        }

        public static IReadOnlyList<string> Forecast(ForecastSnapshot snapshot, ForecastThresholds thresholds, string profileName, string hostName, long? fetchedMs) {
            var lines = new List<string>(snapshot.Hours.Count);
            foreach (var hour in snapshot.Hours) {
                if (!hour.HasCloud && !hour.HasLayers) {
                    continue;
                }
                var point = new LinePoint(ForecastMeasurement)
                    .Tag("profile_name", profileName)
                    .Tag("host_name", hostName)
                    .Tag("model", snapshot.ModelId)
                    .Field("cloud", hour.CloudCover)
                    .Field("cloud_low", hour.CloudCoverLow)
                    .Field("cloud_mid", hour.CloudCoverMid)
                    .Field("cloud_high", hour.CloudCoverHigh)
                    .Field("precip", hour.PrecipitationProbability)
                    .Field("effective", ForecastEvaluator.EffectiveCloud(hour, thresholds.Metric))
                    .Field("state", ForecastEvaluator.Classify(hour, thresholds).ToString())
                    .Field("metric", thresholds.Metric.ToString());
                if (fetchedMs.HasValue) {
                    point.Field("fetched", fetchedMs.Value);
                }
                lines.Add(point.ToLine(hour.StartUtc));
            }
            return lines;
        }

        public static string Connected(string eventsMeasurement, string profileName, string hostName, DateTime utc) {
            return new LinePoint(eventsMeasurement)
                .Tag("name", "clearometer_connected")
                .Tag("profile_name", profileName)
                .Tag("host_name", hostName)
                .Field("title", "Clear-O-Meter")
                .Field("text", "Clear-O-Meter connected")
                .ToLine(utc);
        }
    }
}
