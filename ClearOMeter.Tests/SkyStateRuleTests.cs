using NINA.Plugin.ClearOMeter.Settings;
using NINA.Plugin.ClearOMeter.Sky;
using NUnit.Framework;

namespace ClearOMeter.Tests {

    [TestFixture]
    public class SkyStateRuleTests {
        private static readonly string FixturePath = Path.Combine(TestContext.CurrentContext.TestDirectory, "Data", "recorded-years.csv");
        private const double ClearThreshold = 20d;
        private const double OvercastThreshold = 80d;
        private const int TrainingDays = 90;

        private List<SkyHistoryRecord> rows;
        private Dictionary<DateTime, SkyHistoryRecord> byHour;
        private Dictionary<DateTime, SkyState> degrees;
        private Dictionary<DateTime, SkyState> percentage;

        [OneTimeSetUp]
        public void ReplayTheRecord() {
            rows = File.ReadAllLines(FixturePath).Skip(1).Select(SkyHistoryStore.ParseLine)
                .Where(r => r != null && !double.IsNaN(r.Sky)).OrderBy(r => r.HourStartUtc).ToList();
            Assert.That(rows.Count, Is.GreaterThan(15000), $"not enough recorded hours at {FixturePath}");
            byHour = rows.ToDictionary(r => r.HourStartUtc);
            degrees = Replay(CalibrationChart.BaselineMetric, (fit, r) => {
                var (clearTo, overcastFrom) = fit.Boundaries(SkyContext.From(r));
                return SkyStateBlender.ClassifyTemperature(r.Sky, clearTo, overcastFrom, SkyState.Unknown);
            });
            percentage = Replay(CloudCoverMetric.LowMidHalfHigh,
                (fit, r) => SkyStateBlender.Classify(fit.ToPercent(r.Sky, SkyContext.From(r)), ClearThreshold, OvercastThreshold));
        }

        private Dictionary<DateTime, SkyState> Replay(CloudCoverMetric metric, Func<SkyCalibrationResult, SkyHistoryRecord, SkyState> judge) {
            var labelled = SkyHistorySelection.ForCalibration(rows, metric).Where(r => r.ModelCloudCover.HasValue).ToList();
            var states = new Dictionary<DateTime, SkyState>();
            var start = 0;
            foreach (var day in labelled.GroupBy(r => r.HourStartUtc.Date).OrderBy(g => g.Key)) {
                while (start < labelled.Count && labelled[start].HourStartUtc < day.Key.AddDays(-TrainingDays)) {
                    start++;
                }
                var train = labelled.Skip(start).TakeWhile(r => r.HourStartUtc < day.Key).ToList();
                if (train.Count < 40) {
                    continue;
                }
                var fit = SkyCalibration.Fit(train, ClearThreshold, OvercastThreshold);
                if (!fit.IsValid) {
                    continue;
                }
                foreach (var r in day.Where(r => SkyCalibration.BandFor(r.SunAltitude) == SunBand.Night)) {
                    states[r.HourStartUtc] = judge(fit, r);
                }
            }
            return states;
        }

        private static SkyState Layers(SkyHistoryRecord r) {
            if (!r.CloudTotal.HasValue || !r.CloudLow.HasValue || !r.CloudMid.HasValue || !r.CloudHigh.HasValue) {
                return SkyState.Unknown;
            }
            if (r.CloudTotal <= 10 && r.CloudLow <= 5 && r.CloudMid <= 5 && r.CloudHigh <= 20) {
                return SkyState.Clear;
            }
            var lowAndMid = 100d * (1d - (1d - r.CloudLow.Value / 100d) * (1d - r.CloudMid.Value / 100d));
            return lowAndMid >= 90d ? SkyState.Overcast : SkyState.Cloudy;
        }

        private SkyState Unambiguous(DateTime hour) {
            if (!byHour.TryGetValue(hour.AddHours(-1), out var before) || !byHour.TryGetValue(hour.AddHours(1), out var after)) {
                return SkyState.Unknown;
            }
            var state = Layers(byHour[hour]);
            return (state is SkyState.Clear or SkyState.Overcast) && Layers(before) == state && Layers(after) == state ? state : SkyState.Unknown;
        }

        private SkyState Forecast(DateTime hour) {
            var cloud = byHour[hour].CloudFor(CloudCoverMetric.LowMidHalfHigh);
            if (!cloud.HasValue) {
                return SkyState.Unknown;
            }
            return cloud <= ClearThreshold ? SkyState.Clear : cloud >= OvercastThreshold ? SkyState.Overcast : SkyState.Cloudy;
        }

        private List<DateTime> Hours(Func<DateTime, SkyState> truth, SkyState state, Func<DateTime, bool> keep = null) {
            return degrees.Keys.Where(h => percentage.ContainsKey(h) && truth(h) == state && (keep == null || keep(h))).ToList();
        }

        private static double Share(Dictionary<DateTime, SkyState> states, List<DateTime> hours, SkyState read) {
            Assert.That(hours, Has.Count.GreaterThan(100), "too few hours to judge");
            return 100d * hours.Count(h => states[h] == read) / hours.Count;
        }

        [Test]
        public void MostClearNightsReadClear() {
            var unambiguous = Share(degrees, Hours(Unambiguous, SkyState.Clear), SkyState.Clear);
            var forecast = Share(degrees, Hours(Forecast, SkyState.Clear), SkyState.Clear);
            TestContext.Out.WriteLine($"clear in every layer: {unambiguous:0.0}% read Clear; forecast at or below {ClearThreshold:0}%: {forecast:0.0}%");
            Assert.That(unambiguous, Is.GreaterThan(96d), "an unambiguously clear night should read Clear");
            Assert.That(forecast, Is.GreaterThan(93d), "and so should most of the nights the forecast calls clear");
        }

        [Test]
        public void SolidOvercastIsRarelyTakenForClear() {
            var overcast = Hours(Unambiguous, SkyState.Overcast);
            var clear = Share(degrees, overcast, SkyState.Clear);
            var read = Share(degrees, overcast, SkyState.Overcast);
            TestContext.Out.WriteLine($"low and mid cloud at 90% or more: {clear:0.0}% read Clear, {read:0.0}% read Overcast");
            Assert.That(clear, Is.LessThan(5d), "imaging under a solid deck is the mistake that costs a night");
            Assert.That(read, Is.GreaterThan(85d));
        }

        [Test]
        public void EverySeasonHoldsUp() {
            foreach (var (name, months, floor) in new[] {
                         ("winter", new[] { 12, 1, 2 }, 89d),
                         ("spring", new[] { 3, 4, 5 }, 96d),
                         ("summer", new[] { 6, 7, 8 }, 96d),
                         ("autumn", new[] { 9, 10, 11 }, 96d) }) {
                var share = Share(degrees, Hours(Unambiguous, SkyState.Clear, h => months.Contains(h.Month)), SkyState.Clear);
                TestContext.Out.WriteLine($"{name,-7} {share:0.0}% of clear nights read Clear");
                Assert.That(share, Is.GreaterThan(floor), $"{name} should hold up");
            }
        }

        [Test]
        public void ItReadsFarMoreClearNightsClearThanThePercentageItReplaced() {
            var hours = Hours(Forecast, SkyState.Clear);
            var now = Share(degrees, hours, SkyState.Clear);
            var before = Share(percentage, hours, SkyState.Clear);
            TestContext.Out.WriteLine($"nights the forecast calls clear, read Clear: {before:0.0}% by percentage, {now:0.0}% by degrees above clear");
            Assert.That(now, Is.GreaterThan(before + 10d));
        }
    }
}
