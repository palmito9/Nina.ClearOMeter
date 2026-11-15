using NINA.Plugin.ClearOMeter.Forecast;
using NINA.Plugin.ClearOMeter.Settings;
using NINA.Plugin.ClearOMeter;
using System;
using System.Linq;
using NUnit.Framework;

namespace ClearOMeter.Tests {

    // The revision counter is what makes a settings change reach the sequence blocks: they compare it on their own
    // refresh tick rather than subscribing to the long-lived settings object, which would leak a handler per block.
    [TestFixture]
    public class SettingsRevisionTests {

        private sealed class Counter {
            private int lastRevision = -1;

            public bool WouldRebuild(int revision) {
                var changed = revision != lastRevision;
                lastRevision = revision;
                return changed;
            }
        }

        [Test]
        public void ARevisionChangeForcesExactlyOneRebuild() {
            var counter = new Counter();
            Assert.That(counter.WouldRebuild(0), Is.True, "first look always builds");
            Assert.That(counter.WouldRebuild(0), Is.False, "nothing changed");
            Assert.That(counter.WouldRebuild(1), Is.True, "a setting changed");
            Assert.That(counter.WouldRebuild(1), Is.False, "and only once");
        }

        // Thresholds and the metric are read at classification time, so changing them changes the verdict for the
        // same forecast data - which is what has to reach the blocks.
        [Test]
        public void ChangingAThresholdChangesTheVerdictForUnchangedData() {
            var hour = new ForecastHour(new DateTime(2026, 9, 18, 20, 0, 0, DateTimeKind.Utc), 30, 0, 30, 0, 0);

            var strict = new ForecastThresholds(20, 20, 80, true, CloudCoverMetric.CombinedLayers);
            var relaxed = new ForecastThresholds(40, 20, 80, true, CloudCoverMetric.CombinedLayers);

            Assert.That(ForecastEvaluator.Classify(hour, strict), Is.EqualTo(SkyState.Cloudy));
            Assert.That(ForecastEvaluator.Classify(hour, relaxed), Is.EqualTo(SkyState.Clear));
        }
    }

    // The chart offers every period the API can serve, and draws only the hours that came back.
    [TestFixture]
    public class ForecastPeriodTests {
        private static readonly DateTime Now = new DateTime(2026, 9, 20, 12, 0, 0, DateTimeKind.Local);

        private static ForecastSnapshot Covering(int hours) {
            var start = Now.ToUniversalTime();
            var slots = Enumerable.Range(0, hours)
                .Select(i => new ForecastHour(new DateTime(start.Year, start.Month, start.Day, start.Hour, 0, 0, DateTimeKind.Utc).AddHours(i), 10, 0))
                .ToList();
            return ForecastSnapshot.Success(DateTime.UtcNow, "m", 46.5, 6.6, slots);
        }

        [Test]
        public void EveryPeriodTheApiCanServeIsOffered() {
            var periods = ClearOMeterPlugin.BuildForecastPeriods();

            // Not the days a particular model is thought to return: a horizon is the model's own business and can
            // change without notice, so the list is the API's limit and the chart shows what actually arrives.
            Assert.That(periods.Select(p => p.Days), Is.EqualTo(Enumerable.Range(1, OpenMeteoClient.MaxForecastDays)));
            Assert.That(periods.First().Label, Is.EqualTo("1 day"));
            Assert.That(periods.Last().Label, Is.EqualTo(OpenMeteoClient.MaxForecastDays + " days"));
        }

        [Test]
        public void TheChartEndsWhereTheForecastDoes() {
            // Eight days asked for, five delivered: the chart stops at five rather than drawing three days of blank.
            var delivered = Covering(5 * 24);
            var asked = Now.AddDays(8);
            Assert.That(ClearOMeterRuntime.ClipToCoverage(delivered, asked, Now),
                Is.EqualTo(delivered.CoverageEndUtc.ToLocalTime()));

            // A model that covers the whole period is left alone.
            Assert.That(ClearOMeterRuntime.ClipToCoverage(Covering(10 * 24), asked, Now), Is.EqualTo(asked));

            // And neither a missing forecast nor a stale one that ended before now collapses the chart.
            Assert.That(ClearOMeterRuntime.ClipToCoverage(null, asked, Now), Is.EqualTo(asked));
            Assert.That(ClearOMeterRuntime.ClipToCoverage(ForecastSnapshot.Failure(DateTime.UtcNow, "m", 0, 0, "offline"), asked, Now),
                Is.EqualTo(asked));
            Assert.That(ClearOMeterRuntime.ClipToCoverage(delivered, asked, Now.AddDays(9)), Is.EqualTo(asked));
        }
    }
}
