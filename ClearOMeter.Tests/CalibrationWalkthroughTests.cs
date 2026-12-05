using NINA.Plugin.ClearOMeter;
using NINA.Plugin.ClearOMeter.Forecast;
using NINA.Plugin.ClearOMeter.Settings;
using NINA.Plugin.ClearOMeter.Sky;
using NUnit.Framework;
using System;

namespace ClearOMeter.Tests {

    // An executable walkthrough of the calibration chain: recorded hours -> model labels -> robust fit -> live cloud %.
    // Numbers are printed so the behaviour can be inspected, and asserted so it cannot drift unnoticed.
    [TestFixture]
    public class CalibrationWalkthroughTests {
        private const double AnchorClear = 10d;
        private const double AnchorOvercast = 90d;
        private static readonly DateTime Start = new DateTime(2026, 1, 5, 18, 0, 0, DateTimeKind.Utc);

        // A plausible IR sensor through a working correction: a clear sky reads far below the air, warming as the
        // air grows damp, while an overcast sky reads close to the air whatever the humidity.
        private static double ClearSky(double humidity) => -35 + (0.18 * humidity);

        private static double OvercastSky(double humidity) => -4;

        private static List<SkyHistoryRecord> RecordedNights(int nights) {
            var random = new Random(20260105);
            var records = new List<SkyHistoryRecord>();
            var hour = 0;
            for (var night = 0; night < nights; night++) {
                // The air dries and dampens from night to night, which is what moves a clear sky reading.
                var humidity = 30 + ((night * 37) % 55) + (random.NextDouble() * 4);
                var ambient = -2 + (night * 0.7) + (random.NextDouble() * 2);
                for (var i = 0; i < 4; i++) {
                    var noise = (random.NextDouble() - 0.5) * 2.0;
                    var overcastHour = (night + i) % 3 == 0;
                    var middlingHour = (night + i) % 7 == 0;
                    double sky, model;
                    if (middlingHour) {
                        // The model is unsure: these hours must be ignored entirely, whatever the sensor read.
                        sky = -18 + noise;
                        model = 55;
                    } else if (overcastHour) {
                        sky = OvercastSky(humidity) + noise;
                        model = 95 + random.Next(0, 6);
                    } else {
                        sky = ClearSky(humidity) + noise;
                        model = random.Next(0, 8);
                    }
                    records.Add(new SkyHistoryRecord {
                        HourStartUtc = Start.AddHours(hour++),
                        Latitude = 46.52,
                        Longitude = 6.63,
                        Sky = Math.Round(sky, 2),
                        Ambient = Math.Round(ambient, 2),
                        Humidity = Math.Round(humidity, 1),
                        SampleCount = 340,
                        ModelCloudCover = model,
                        LabelResolved = true
                    });
                }
                hour += 20;
            }
            return records;
        }

        [Test]
        public void Walkthrough_FromRecordedHoursToLiveCloudPercent() {
            var records = RecordedNights(20);

            TestContext.Progress.WriteLine($"Recorded hours: {records.Count}");
            TestContext.Progress.WriteLine($"  clear anchors    (model <= {AnchorClear:0}%): {records.Count(r => r.ModelCloudCover <= AnchorClear)}");
            TestContext.Progress.WriteLine($"  overcast anchors (model >= {AnchorOvercast:0}%): {records.Count(r => r.ModelCloudCover >= AnchorOvercast)}");
            TestContext.Progress.WriteLine($"  ignored (model in between): {records.Count(r => r.ModelCloudCover > AnchorClear && r.ModelCloudCover < AnchorOvercast)}");
            TestContext.Progress.WriteLine($"  humidity range: {records.Min(r => r.Humidity):0} to {records.Max(r => r.Humidity):0} %");

            var calibration = SkyCalibration.Fit(records, AnchorClear, AnchorOvercast);
            TestContext.Progress.WriteLine(string.Empty);
            TestContext.Progress.WriteLine($"Fit: {calibration.Description}");

            Assert.That(calibration.IsValid, Is.True);
            Assert.That(calibration.ClearIntercept, Is.EqualTo(ClearSky(55)).Within(2.5), "recovers the clear baseline");
            Assert.That(calibration.OvercastIntercept, Is.EqualTo(-4).Within(1.5));

            TestContext.Progress.WriteLine(string.Empty);
            TestContext.Progress.WriteLine("Live readings mapped to cloud cover:");
            foreach (var sky in new[] { -30.0, -25.0, -20.0, -12.0, -4.0 }) {
                var percent = calibration.ToPercent(sky);
                var manual = new ManualSkyMapping(-5, 0).ToPercent(sky);
                TestContext.Progress.WriteLine($"  sky {sky,6:0.0} C -> calibrated {percent,5:0}%   (manual -5/0 would say {manual,3:0}%)");
            }

            // The fit is what puts a reading on the scale. This sensor's clear sky reads nowhere near the -5 the
            // manual pair assumes, so at -20 the manual pair calls the sky perfectly clear while the fit, which has
            // seen what this sensor reads on a clear night, does not.
            Assert.That(new ManualSkyMapping(-5, 0).ToPercent(-20), Is.EqualTo(0));
            Assert.That(calibration.ToPercent(-20), Is.GreaterThan(10));
            Assert.That(calibration.ToPercent(-4), Is.EqualTo(100).Within(1));
        }

        [Test]
        public void Walkthrough_StaysUncalibratedUntilBothAnchorsAreFull() {
            var early = SkyCalibration.Fit(RecordedNights(2), AnchorClear, AnchorOvercast);
            TestContext.Progress.WriteLine($"After 2 nights: {early.Description}");
            Assert.That(early.IsValid, Is.False, "falls back to the manual thresholds until there is enough evidence");
            Assert.That(early.Status, Does.Contain("Uncalibrated"));
        }
    }

    // The calibration learns from hours the model labels clear or overcast, so those labels have to be the same
    // cloud number every other part of the plugin judges on. They were the model's raw total, which at a site where
    // the total and the layers disagree silently discards hours the configured metric calls clear.
    [TestFixture]
    public class AnchorLabellingTests {
        private const double AnchorClear = 10d;
        private static readonly DateTime Hour = new DateTime(2026, 9, 18, 22, 0, 0, DateTimeKind.Utc);

        [Test]
        public void AnHourIsLabelledWithTheConfiguredMetricNotTheModelTotal() {
            // MeteoSwiss has been observed reporting a high total with every layer at zero.
            var hour = new ForecastHour(Hour, 47, 0, 0, 0, 0);

            Assert.That(ForecastEvaluator.EffectiveCloud(hour, CloudCoverMetric.ModelTotal), Is.EqualTo(47));
            Assert.That(ForecastEvaluator.EffectiveCloud(hour, CloudCoverMetric.CombinedLayers), Is.EqualTo(0));

            // Only the second of those is below the clear anchor threshold, so which number is stored decides
            // whether this hour ever teaches the calibration anything.
            Assert.That(ForecastEvaluator.EffectiveCloud(hour, CloudCoverMetric.ModelTotal).Value,
                Is.GreaterThan(AnchorClear));
            Assert.That(ForecastEvaluator.EffectiveCloud(hour, CloudCoverMetric.CombinedLayers).Value,
                Is.LessThanOrEqualTo(AnchorClear));
        }
    }

    // The chart's bands and colours read the thresholds in degrees. The state reads them through whichever mapping
    // is active, so the two have to agree: a reading the plugin calls cloudy must not be drawn in the clear colour.
    [TestFixture]
    public class DegreeThresholdTests {

        private static SkyCalibrationResult Fitted(double clear, double overcast) {
            return new SkyCalibrationResult {
                IsValid = true,
                ClearIntercept = clear,
                OvercastIntercept = overcast
            };
        }

        [Test]
        public void TheManualPairIsUsedWhenNoCalibrationIsInPlay() {
            Assert.That(ClearOMeterRuntime.DegreeThresholdsFor(null, true, -5, 0, SkyContext.Unknown), Is.EqualTo((-5d, 0d)));
            Assert.That(ClearOMeterRuntime.DegreeThresholdsFor(Fitted(-18, -6), false, -5, 0, SkyContext.Unknown), Is.EqualTo((-5d, 0d)),
                "a calibration that is switched off changes nothing");
            Assert.That(ClearOMeterRuntime.DegreeThresholdsFor(new SkyCalibrationResult { IsValid = false }, true, -5, 0, SkyContext.Unknown),
                Is.EqualTo((-5d, 0d)), "nor one that could not be fitted");
        }

        [Test]
        public void ACalibrationInUseSuppliesTheThresholdsInstead() {
            var thresholds = ClearOMeterRuntime.DegreeThresholdsFor(Fitted(-18, -6), true, -5, 0, SkyContext.Unknown);
            Assert.That(thresholds, Is.EqualTo((-18d + SkyCalibration.ClearExcess, -18d + SkyCalibration.MinOvercastExcess)),
                "the limits the state is judged by, not the manual pair");
            Assert.That(thresholds, Is.EqualTo(Fitted(-18, -6).Boundaries(SkyContext.Unknown)));
        }

        [Test]
        public void BaselinesThatDoNotSeparateFallBackToTheManualPair() {
            // A fit whose two baselines have crossed would colour everything one way; better the setting the user
            // can see and change.
            Assert.That(ClearOMeterRuntime.DegreeThresholdsFor(Fitted(-6, -18), true, -5, 0, SkyContext.Unknown), Is.EqualTo((-5d, 0d)));
        }
    }
}
