using NINA.Plugin.ClearOMeter.Forecast;
using NINA.Plugin.ClearOMeter.Settings;
using NUnit.Framework;

namespace ClearOMeter.Tests {

    [TestFixture]
    public class OpenMeteoClientTests {

        [Test]
        public void BuildUrl_UsesSeamlessModelUnixTimeAndInvariantCulture() {
            var previous = Thread.CurrentThread.CurrentCulture;
            try {
                Thread.CurrentThread.CurrentCulture = new System.Globalization.CultureInfo("fr-CH");
                var url = OpenMeteoClient.BuildUrl(ForecastModels.MeteoSwiss, 46.52, 6.63, 3, 1);
                Assert.That(url, Does.Contain("latitude=46.52&longitude=6.63"));
                Assert.That(url, Does.Contain("models=meteoswiss_icon_seamless"));
                Assert.That(url, Does.Contain("cloud_cover,cloud_cover_low,cloud_cover_mid,cloud_cover_high,precipitation_probability"));
                Assert.That(url, Does.Contain("forecast_days=3&past_days=1"));
                Assert.That(url, Does.Contain("timeformat=unixtime"));
            } finally {
                Thread.CurrentThread.CurrentCulture = previous;
            }
        }

        [Test]
        public void BuildUrl_ClampsDays() {
            var url = OpenMeteoClient.BuildUrl(ForecastModels.BestMatch, 0, 0, 20, 200);
            Assert.That(url, Does.Contain("forecast_days=8&past_days=92"));
        }

        [TestCase(0, 3)]
        [TestCase(6, 3)]
        [TestCase(30, 3)]
        [TestCase(72, 5)]
        [TestCase(200, 8)]
        public void ForecastDaysFor_MatchesPrototypeScaling(int hours, int expected) {
            Assert.That(OpenMeteoClient.ForecastDaysFor(TimeSpan.FromHours(hours)), Is.EqualTo(expected));
        }

        [Test]
        public void Parse_ReadsNullsAsMissing() {
            var body = "{\"hourly\":{\"time\":[1767222000,1767225600],\"cloud_cover\":[12,null],\"precipitation_probability\":[0,null]}}";
            var hours = OpenMeteoClient.Parse(body);
            Assert.That(hours, Has.Count.EqualTo(2));
            Assert.That(hours[0].StartUtc, Is.EqualTo(new DateTime(2025, 12, 31, 23, 0, 0, DateTimeKind.Utc)));
            Assert.That(hours[0].CloudCover, Is.EqualTo(12));
            Assert.That(hours[1].HasCloud, Is.False);
        }

        [Test]
        public void Parse_PrecipitationProbabilityDescribesThePrecedingHour() {
            var body = "{\"hourly\":{\"time\":[1767222000,1767225600,1767229200],\"cloud_cover\":[10,20,30],\"precipitation_probability\":[5,60,15]}}";
            var hours = OpenMeteoClient.Parse(body);
            Assert.That(hours[0].PrecipitationProbability, Is.EqualTo(60), "the value stamped 00:00 is for 23:00-00:00");
            Assert.That(hours[1].PrecipitationProbability, Is.EqualTo(15));
            Assert.That(hours[2].PrecipitationProbability, Is.Null, "its value would be stamped after the response ends");
            Assert.That(hours.Select(h => h.CloudCover), Is.EqualTo(new double?[] { 10, 20, 30 }), "cloud cover is instantaneous and stays put");
        }

        [Test]
        public void Parse_PrecipitationAcrossAGapIsMissing() {
            var body = "{\"hourly\":{\"time\":[1767222000,1767229200],\"cloud_cover\":[10,30],\"precipitation_probability\":[5,15]}}";
            var hours = OpenMeteoClient.Parse(body);
            Assert.That(hours[0].PrecipitationProbability, Is.Null, "00:00 is missing, and 01:00 belongs to 00:00-01:00");
        }

        [Test]
        public void Parse_ErrorResponseThrows() {
            Assert.Throws<FormatException>(() => OpenMeteoClient.Parse("{\"error\":true,\"reason\":\"bad model\"}"));
        }

        [Test]
        public void Parse_MismatchedArraysThrow() {
            Assert.Throws<FormatException>(() => OpenMeteoClient.Parse("{\"hourly\":{\"time\":[1,2],\"cloud_cover\":[1],\"precipitation_probability\":[1,2]}}"));
        }
    }

    [TestFixture]
    public class ForecastEvaluatorTests {
        private static readonly ForecastThresholds Thresholds = new ForecastThresholds(20, 20, 80);
        private static readonly DateTime Base = new DateTime(2026, 9, 17, 20, 0, 0, DateTimeKind.Utc);

        private static ForecastSnapshot Snapshot(params (double? cloud, double? precip)[] hours) {
            var list = hours.Select((h, i) => new ForecastHour(Base.AddHours(i), h.cloud, h.precip)).ToList();
            return ForecastSnapshot.Success(Base, ForecastModels.MeteoSwiss.Id, 46.5, 6.6, list);
        }

        [TestCase(10d, 5d, SkyState.Clear)]
        [TestCase(10d, 50d, SkyState.Cloudy)]
        [TestCase(50d, 0d, SkyState.Cloudy)]
        [TestCase(80d, 0d, SkyState.Overcast)]
        public void Classify(double cloud, double precip, SkyState expected) {
            Assert.That(ForecastEvaluator.Classify(new ForecastHour(Base, cloud, precip), Thresholds), Is.EqualTo(expected));
        }

        [Test]
        public void Classify_NullIsUnknown() {
            Assert.That(ForecastEvaluator.Classify(new ForecastHour(Base, null, 0), Thresholds), Is.EqualTo(SkyState.Unknown));
        }

        [Test]
        public void EvaluateRun_AllClear() {
            var result = ForecastEvaluator.EvaluateRun(Snapshot((0, 0), (5, 0), (10, 10)), Base, 3, Thresholds);
            Assert.That(result.IsClear, Is.True);
            Assert.That(result.CheckedHours, Has.Count.EqualTo(3));
        }

        [Test]
        public void EvaluateRun_IncludesHourInProgress() {
            var result = ForecastEvaluator.EvaluateRun(Snapshot((90, 0), (0, 0), (0, 0)), Base.AddMinutes(37), 2, Thresholds);
            Assert.That(result.IsClear, Is.False);
            Assert.That(result.CheckedHours[0].StartUtc, Is.EqualTo(Base));
        }

        [Test]
        public void EvaluateRun_OneBadHourFails() {
            var result = ForecastEvaluator.EvaluateRun(Snapshot((0, 0), (40, 0), (0, 0)), Base, 3, Thresholds);
            Assert.That(result.IsClear, Is.False);
        }

        [Test]
        public void EvaluateRun_BeyondRangeFailsClosed() {
            var result = ForecastEvaluator.EvaluateRun(Snapshot((0, 0), (0, 0)), Base, 3, Thresholds);
            Assert.That(result.IsClear, Is.False);
            Assert.That(result.Reason, Does.Contain("No forecast slot"));
        }

        [Test]
        public void EvaluateRun_NullDataFailsClosed() {
            var result = ForecastEvaluator.EvaluateRun(Snapshot((0, 0), (null, null), (0, 0)), Base, 3, Thresholds);
            Assert.That(result.IsClear, Is.False);
            Assert.That(result.Reason, Does.Contain("missing"));
        }

        [Test]
        public void EvaluateRun_FailedFetchFailsClosed() {
            var result = ForecastEvaluator.EvaluateRun(ForecastSnapshot.Failure(Base, ForecastModels.MeteoSwiss.Id, 0, 0, "offline"), Base, 1, Thresholds);
            Assert.That(result.IsClear, Is.False);
        }

        // "At least N clear hours within the next M hours": the run may start anywhere inside the window.
        [Test]
        public void FindClearRun_FindsARunThatStartsLaterInTheWindow() {
            var snapshot = Snapshot((90, 0), (90, 0), (0, 0), (5, 0), (10, 0), (90, 0));
            var result = ForecastEvaluator.FindClearRun(snapshot, Base, Base.AddHours(6), 3, Thresholds);
            Assert.That(result.IsClear, Is.True);
            Assert.That(result.WindowStartUtc, Is.EqualTo(Base.AddHours(2)), "the run starts at the third hour");
            Assert.That(result.CheckedHours, Has.Count.EqualTo(3));
        }

        [Test]
        public void FindClearRun_RunMustFitInsideTheWindow() {
            var snapshot = Snapshot((90, 0), (0, 0), (0, 0), (0, 0));
            Assert.That(ForecastEvaluator.FindClearRun(snapshot, Base, Base.AddHours(3), 3, Thresholds).IsClear, Is.False,
                "only two clear hours fall inside a three hour window");
            Assert.That(ForecastEvaluator.FindClearRun(snapshot, Base, Base.AddHours(4), 3, Thresholds).IsClear, Is.True);
        }

        [Test]
        public void FindClearRun_ScatteredClearHoursDoNotCount() {
            var snapshot = Snapshot((0, 0), (90, 0), (0, 0), (90, 0), (0, 0));
            var result = ForecastEvaluator.FindClearRun(snapshot, Base, Base.AddHours(5), 2, Thresholds);
            Assert.That(result.IsClear, Is.False);
            Assert.That(result.Reason, Does.Contain("Longest clear stretch is 1h"));
        }

        [Test]
        public void FindClearRun_MissingDataBreaksARun() {
            var snapshot = Snapshot((0, 0), (null, null), (0, 0));
            var result = ForecastEvaluator.FindClearRun(snapshot, Base, Base.AddHours(3), 2, Thresholds);
            Assert.That(result.IsClear, Is.False);
            Assert.That(result.Reason, Does.Contain("missing data"));
        }

        [Test]
        public void FindClearRun_FailedFetchFailsClosed() {
            var failed = ForecastSnapshot.Failure(Base, ForecastModels.MeteoSwiss.Id, 0, 0, "offline");
            Assert.That(ForecastEvaluator.FindClearRun(failed, Base, Base.AddHours(6), 2, Thresholds).IsClear, Is.False);
        }

        [Test]
        public void NearTerm_IsWorstOfCurrentAndNextHour() {
            var snapshot = Snapshot((0, 0), (85, 0));
            Assert.That(ForecastEvaluator.NearTerm(snapshot, Base.AddMinutes(10), Thresholds), Is.EqualTo(SkyState.Overcast));
        }

        [Test]
        public void NearTerm_MissingNextHourIsUnknown() {
            var snapshot = Snapshot((0, 0));
            Assert.That(ForecastEvaluator.NearTerm(snapshot, Base.AddMinutes(10), Thresholds), Is.EqualTo(SkyState.Unknown));
        }
    }
}
