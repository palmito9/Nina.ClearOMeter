using NINA.Plugin.ClearOMeter.Settings;
using NINA.Plugin.ClearOMeter.Sky;
using NUnit.Framework;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace ClearOMeter.Tests {

    // Recorded hours from a real station, run through the real fitting code, to judge a change to the calibration on
    // what it does to data rather than on how reasonable it sounds. Whole days are held out rather than single hours:
    // hours from one night are so alike that keeping some of a night in the fit flatters any model, which is how a
    // second fitted term looked worth having when it was worth nothing.
    //
    // The fixture is a night sky measured at a real site, with the coordinates rounded. It is not a specification:
    // one station, one September, one climate. The bounds below are there to catch a change for the worse, not to
    // say what a good calibration is everywhere.
    [TestFixture]
    public class BacktestTests {
        private static readonly string FixturePath = Path.Combine(TestContext.CurrentContext.TestDirectory, "Data", "recorded-hours.csv");

        private const double AnchorClear = 10d;
        private const double AnchorOvercast = 90d;

        private static IReadOnlyList<SkyHistoryRecord> Recorded() {
            var rows = File.ReadAllLines(FixturePath).Skip(1).Select(SkyHistoryStore.ParseLine).Where(r => r != null).ToList();
            Assert.That(rows, Is.Not.Empty, $"no recorded hours at {FixturePath}");
            return rows;
        }

        private static IReadOnlyList<SkyHistoryRecord> ClearAnchors(IEnumerable<SkyHistoryRecord> rows) {
            return rows.Select(r => r.WithMetric(CloudCoverMetric.LowAndMid))
                .Where(r => r.ModelCloudCover.HasValue && r.ModelCloudCover.Value <= AnchorClear && !double.IsNaN(r.Sky))
                .ToList();
        }

        // Median error in degrees when the baseline meets a night it was not fitted on.
        private static double ErrorOnUnseenDays(IReadOnlyList<SkyHistoryRecord> anchors) {
            var errors = new List<double>();
            foreach (var day in anchors.Select(r => r.HourStartUtc.Date).Distinct()) {
                var train = anchors.Where(r => r.HourStartUtc.Date != day).ToList();
                var test = anchors.Where(r => r.HourStartUtc.Date == day).ToList();
                if (test.Count < 3 || train.Count < 20) {
                    continue;
                }
                var fit = SkyCalibration.FitBaselineFor(train);
                errors.Add(SkyCalibration.Median(test.Select(r => Math.Abs(r.Sky - fit.Baseline())).ToList()));
            }
            Assert.That(errors, Is.Not.Empty, "not enough days in the fixture to hold one out");
            return SkyCalibration.Median(errors);
        }

        [Test]
        public void TheBaselineIsTheMedianOfItsClass() {
            var anchors = ClearAnchors(Recorded());
            var error = ErrorOnUnseenDays(anchors);
            TestContext.Out.WriteLine($"{anchors.Count} clear hours, median error on a held-out day: {error:0.00} degC");

            // A flat baseline carries the whole night-to-night spread as error. This is what that costs, and it is
            // recorded here so that a change claiming to improve on it has a number to beat. Fitting the readings
            // against humidity reached 1.35 degC on the same hours; it was dropped because humidity rises with
            // cloud, so it may only have been fitting mislabelled hours, and explaining the readings is not the
            // same as placing the two thresholds.
            Assert.That(error, Is.LessThan(2.6));
        }

        // Nothing in the fit reads humidity any more, so a station that reports none calibrates identically.
        [Test]
        public void AStationWithoutHumidityCalibratesTheSame() {
            var rows = Recorded().Select(r => r.WithMetric(CloudCoverMetric.ModelTotal)).ToList();
            var dry = Recorded().Select(Dry).Select(r => r.WithMetric(CloudCoverMetric.ModelTotal)).ToList();

            var withHumidity = SkyCalibration.Fit(rows, AnchorClear, AnchorOvercast);
            var without = SkyCalibration.Fit(dry, AnchorClear, AnchorOvercast);
            TestContext.Out.WriteLine(withHumidity.Description);

            Assert.That(without.ClearBaseline(), Is.EqualTo(withHumidity.ClearBaseline()));
            Assert.That(without.OvercastBaseline(), Is.EqualTo(withHumidity.OvercastBaseline()));
            Assert.That(without.IsValid, Is.EqualTo(withHumidity.IsValid));
        }

        // Which cloud number the sensor actually agrees with, measured rather than argued. Rank correlation, so it
        // asks only whether the forecast orders the hours the way the sky did - not whether the two scales match.
        [Test]
        public void CountingCirrusAtHalfAgreesWithTheSensorBestOfTheLayerMetrics() {
            var rows = Recorded();
            var scores = new[] {
                    CloudCoverMetric.LowMidHalfHigh, CloudCoverMetric.LowAndMid, CloudCoverMetric.CombinedLayers,
                    CloudCoverMetric.ModelTotal, CloudCoverMetric.HighOnly, CloudCoverMetric.LowOnly
                }
                .ToDictionary(metric => metric, metric => Agreement(rows, metric));

            foreach (var score in scores.OrderByDescending(s => s.Value)) {
                TestContext.Out.WriteLine($"{score.Key,-16} rho {score.Value,+6:0.000}");
            }

            Assert.That(scores[CloudCoverMetric.LowMidHalfHigh], Is.GreaterThan(scores[CloudCoverMetric.LowAndMid]),
                "ignoring cirrus loses information the sensor sees");
            Assert.That(scores[CloudCoverMetric.LowMidHalfHigh], Is.GreaterThan(scores[CloudCoverMetric.ModelTotal]),
                "counting cirrus in full is worse than counting half of it");
            Assert.That(scores[CloudCoverMetric.LowMidHalfHigh], Is.GreaterThan(scores[CloudCoverMetric.CombinedLayers]));
        }

        // Spearman's rank correlation between the forecast cloud and the reading.
        private static double Agreement(IEnumerable<SkyHistoryRecord> rows, CloudCoverMetric metric) {
            var pairs = rows.Select(r => r.WithMetric(metric))
                .Where(r => r.ModelCloudCover.HasValue && !double.IsNaN(r.Sky))
                .Select(r => (Cloud: r.ModelCloudCover.Value, r.Sky))
                .ToList();
            var cloud = Ranks(pairs.Select(p => p.Cloud).ToList());
            var sky = Ranks(pairs.Select(p => p.Sky).ToList());
            var meanCloud = cloud.Average();
            var meanSky = sky.Average();
            var covariance = cloud.Zip(sky, (c, s) => (c - meanCloud) * (s - meanSky)).Sum();
            var spread = Math.Sqrt(cloud.Sum(c => Math.Pow(c - meanCloud, 2)) * sky.Sum(s => Math.Pow(s - meanSky, 2)));
            return spread == 0 ? double.NaN : covariance / spread;
        }

        // Average rank for ties, which matter here: a metric that pins most hours at 0% is nearly all ties.
        private static IReadOnlyList<double> Ranks(IReadOnlyList<double> values) {
            var order = Enumerable.Range(0, values.Count).OrderBy(i => values[i]).ToList();
            var ranks = new double[values.Count];
            for (var i = 0; i < order.Count;) {
                var j = i;
                while (j + 1 < order.Count && values[order[j + 1]] == values[order[i]]) {
                    j++;
                }
                var average = ((i + j) / 2d) + 1;
                for (var k = i; k <= j; k++) {
                    ranks[order[k]] = average;
                }
                i = j + 1;
            }
            return ranks;
        }

        private static SkyHistoryRecord Dry(SkyHistoryRecord r) {
            return new SkyHistoryRecord {
                HourStartUtc = r.HourStartUtc, Latitude = r.Latitude, Longitude = r.Longitude,
                Sky = r.Sky, Ambient = r.Ambient, Humidity = double.NaN, SampleCount = r.SampleCount,
                SunAltitude = r.SunAltitude, Model = r.Model,
                CloudTotal = r.CloudTotal, CloudLow = r.CloudLow, CloudMid = r.CloudMid, CloudHigh = r.CloudHigh,
                LabelResolved = r.LabelResolved
            };
        }
    }
}
