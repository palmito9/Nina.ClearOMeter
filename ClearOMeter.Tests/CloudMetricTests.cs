using NINA.Plugin.ClearOMeter.Forecast;
using NINA.Plugin.ClearOMeter.Settings;
using NUnit.Framework;

namespace ClearOMeter.Tests {

    [TestFixture]
    public class CloudMetricTests {
        private static readonly DateTime Base = new DateTime(2026, 9, 18, 14, 0, 0, DateTimeKind.Utc);

        private static ForecastHour Hour(double? total, double? low, double? mid, double? high) {
            return new ForecastHour(Base, total, 0, low, mid, high);
        }

        private static ForecastThresholds Thresholds(CloudCoverMetric metric) {
            return new ForecastThresholds(20, 20, 80, true, metric);
        }

        // The case observed at the user's site: MeteoSwiss ICON reporting 47% total with every layer at zero,
        // on a day the all-sky camera and the IR sensor both showed clear.
        [Test]
        public void ModelTotalCanDisagreeWithItsOwnLayers() {
            var hour = Hour(47, 0, 0, 0);
            Assert.That(ForecastEvaluator.EffectiveCloud(hour, CloudCoverMetric.ModelTotal), Is.EqualTo(47));
            Assert.That(ForecastEvaluator.EffectiveCloud(hour, CloudCoverMetric.CombinedLayers), Is.EqualTo(0));

            Assert.That(ForecastEvaluator.Classify(hour, Thresholds(CloudCoverMetric.ModelTotal)), Is.EqualTo(SkyState.Cloudy));
            Assert.That(ForecastEvaluator.Classify(hour, Thresholds(CloudCoverMetric.CombinedLayers)), Is.EqualTo(SkyState.Clear));
        }

        [Test]
        public void TheOtherObservedHour_50PercentTotalFrom8PercentOfMidCloud() {
            var hour = Hour(50, 0, 8, 0);
            Assert.That(ForecastEvaluator.EffectiveCloud(hour, CloudCoverMetric.CombinedLayers), Is.EqualTo(8));
            Assert.That(ForecastEvaluator.Classify(hour, Thresholds(CloudCoverMetric.CombinedLayers)), Is.EqualTo(SkyState.Clear));
        }

        [Test]
        public void LayersCombineAsRandomOverlapNotAsAMaximum() {
            // Two half-covered layers leave a quarter of the sky clear: 75%, not 50%.
            Assert.That(ForecastEvaluator.EffectiveCloud(Hour(0, 50, 50, 0), CloudCoverMetric.CombinedLayers), Is.EqualTo(75));
            Assert.That(ForecastEvaluator.EffectiveCloud(Hour(0, 100, 0, 0), CloudCoverMetric.CombinedLayers), Is.EqualTo(100));
            Assert.That(ForecastEvaluator.EffectiveCloud(Hour(0, 0, 0, 0), CloudCoverMetric.CombinedLayers), Is.EqualTo(0));
        }

        [Test]
        public void LowAndMidIgnoresCirrus() {
            var cirrusOnly = Hour(90, 0, 0, 90);
            Assert.That(ForecastEvaluator.EffectiveCloud(cirrusOnly, CloudCoverMetric.LowAndMid), Is.EqualTo(0));
            Assert.That(ForecastEvaluator.EffectiveCloud(cirrusOnly, CloudCoverMetric.CombinedLayers), Is.EqualTo(90));
            Assert.That(ForecastEvaluator.Classify(cirrusOnly, Thresholds(CloudCoverMetric.LowAndMid)), Is.EqualTo(SkyState.Clear));
            Assert.That(ForecastEvaluator.Classify(cirrusOnly, Thresholds(CloudCoverMetric.CombinedLayers)), Is.EqualTo(SkyState.Overcast));
        }

        // A model that serves no layers must still work rather than reporting every hour as missing data.
        [Test]
        public void WithoutLayersEveryMetricFallsBackToTheTotal() {
            var noLayers = new ForecastHour(Base, 42, 0);
            foreach (var metric in new[] { CloudCoverMetric.CombinedLayers, CloudCoverMetric.LowAndMid, CloudCoverMetric.ModelTotal }) {
                Assert.That(ForecastEvaluator.EffectiveCloud(noLayers, metric), Is.EqualTo(42), metric.ToString());
                Assert.That(ForecastEvaluator.HasRequiredData(noLayers, Thresholds(metric)), Is.True);
            }
        }

        [Test]
        public void MissingCloudIsStillMissing() {
            var empty = new ForecastHour(Base, null, 0);
            Assert.That(ForecastEvaluator.EffectiveCloud(empty, CloudCoverMetric.CombinedLayers), Is.Null);
            Assert.That(ForecastEvaluator.Classify(empty, Thresholds(CloudCoverMetric.CombinedLayers)), Is.EqualTo(SkyState.Unknown));
        }

        [Test]
        public void ParsedResponseCarriesTheLayers() {
            var body = "{\"hourly\":{\"time\":[1758204000],\"cloud_cover\":[47],\"cloud_cover_low\":[0],\"cloud_cover_mid\":[0],\"cloud_cover_high\":[0],\"precipitation_probability\":[0]}}";
            var hour = OpenMeteoClient.Parse(body)[0];
            Assert.That(hour.CloudCover, Is.EqualTo(47));
            Assert.That(hour.HasLayers, Is.True);
            Assert.That(ForecastEvaluator.EffectiveCloud(hour, CloudCoverMetric.CombinedLayers), Is.EqualTo(0));
        }

        [Test]
        public void RequestAsksForTheLayers() {
            var url = OpenMeteoClient.BuildUrl(ForecastModels.MeteoSwiss, 46.52, 6.63, 3, 1);
            Assert.That(url, Does.Contain("cloud_cover,cloud_cover_low,cloud_cover_mid,cloud_cover_high"));
        }
    
        // The weights measured against three years of readings: low counts in full, mid about half, cirrus a
        // tenth. Regressing the sky reading on the three layer fractions gives 1.00 / 0.49 / 0.09, and scored on
        // clear against overcast with the classes balanced these place 94.2% of confident hours correctly where
        // low + mid + half of high places 89.5%.
        [Test]
        public void TheMeasuredWeightsCountEachLayerByWhatItDoesToTheSensor() {
            var metric = CloudCoverMetric.LowHalfMidTenthHigh;

            // A solid low deck is the whole sky, whichever way it is weighted.
            Assert.That(ForecastEvaluator.EffectiveCloud(Hour(100, 100, 0, 0), metric), Is.EqualTo(100));

            // A sky full of cirrus and nothing below barely registers - the sensor sees straight through it.
            Assert.That(ForecastEvaluator.EffectiveCloud(Hour(100, 0, 0, 100), metric), Is.EqualTo(10));
            Assert.That(ForecastEvaluator.EffectiveCloud(Hour(100, 0, 0, 100), CloudCoverMetric.LowMidHalfHigh), Is.EqualTo(50));

            // Mid cloud counts for about half of what low cloud does.
            Assert.That(ForecastEvaluator.EffectiveCloud(Hour(100, 0, 100, 0), metric), Is.EqualTo(50));
            Assert.That(ForecastEvaluator.EffectiveCloud(Hour(100, 0, 100, 0), CloudCoverMetric.LowMidHalfHigh), Is.EqualTo(100));

            // And they still stack as random overlap rather than adding up.
            Assert.That(ForecastEvaluator.EffectiveCloud(Hour(100, 50, 100, 100), metric), Is.EqualTo(77.5).Within(0.1));
            Assert.That(ForecastEvaluator.EffectiveCloud(Hour(0, 0, 0, 0), metric), Is.EqualTo(0));
        }

        [Test]
        public void TheReportShowsTheNumberEachHourWasJudgedOn() {
            var thresholds = new ForecastThresholds(50, 20, 80, true, CloudCoverMetric.LowMidHalfHigh);
            var cirrus = new ForecastHour(Base, 100, 0, 0, 0, 100);
            var low = new ForecastHour(Base.AddHours(1), 90, 0, 60, 0, 0);
            var snapshot = ForecastSnapshot.Success(Base, "m", 46.5, 6.6, new[] { cirrus, low });

            var result = ForecastEvaluator.EvaluateRun(snapshot, Base, 2, thresholds);
            var lines = ForecastEvaluator.Report(result, thresholds).Split('\n');

            Assert.That(result.Reason, Does.Contain("cloud 60%"));
            Assert.That(lines[1], Does.Contain("cloud= 50%").And.Not.Contain("exceeds"));
            Assert.That(lines[2], Does.Contain("cloud= 60%").And.Contain("exceeds"));
        }
}
}
