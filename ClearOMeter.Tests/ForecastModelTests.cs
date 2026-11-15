using NINA.Plugin.ClearOMeter.Forecast;
using NINA.Plugin.ClearOMeter.Settings;
using NUnit.Framework;

namespace ClearOMeter.Tests {

    [TestFixture]
    public class ForecastModelTests {

        private static SiteLocation Site(double lat, double lon) => new SiteLocation(lat, lon, 500, false);

        [TestCase(46.52, 6.63)]   // Lausanne
        [TestCase(47.37, 8.54)]   // Zurich
        public void Resolve_Auto_UsesMeteoSwissInsideItsDomain(double lat, double lon) {
            Assert.That(ForecastModels.Resolve(ForecastModel.AutoId, Site(lat, lon)), Is.EqualTo(ForecastModels.MeteoSwiss));
        }

        [TestCase(48.85, 2.35)]     // Paris
        [TestCase(51.5, -0.13)]     // London
        [TestCase(-33.9, 18.4)]     // Cape Town
        [TestCase(39.7, -104.9)]    // Denver
        public void Resolve_Auto_UsesBestMatchElsewhere(double lat, double lon) {
            Assert.That(ForecastModels.Resolve(ForecastModel.AutoId, Site(lat, lon)), Is.EqualTo(ForecastModels.BestMatch));
        }

        [Test]
        public void Resolve_ExplicitChoiceWins() {
            Assert.That(ForecastModels.Resolve("gfs_seamless", Site(46.52, 6.63)).Id, Is.EqualTo("gfs_seamless"));
        }

        [Test]
        public void Resolve_UnknownIdFallsBackToAuto() {
            Assert.That(ForecastModels.Resolve("no_such_model", Site(46.52, 6.63)), Is.EqualTo(ForecastModels.MeteoSwiss));
        }

        [Test]
        public void EveryAutoCandidateServesPrecipitationProbability() {
            Assert.That(ForecastModels.MeteoSwiss.SupportsPrecipitationProbability, Is.True);
            Assert.That(ForecastModels.BestMatch.SupportsPrecipitationProbability, Is.True);
        }

        // Meteo-France, UKMO and ARPAE return null precipitation probability for every hour. The variable must not be
        // requested from them, and their threshold must not be applied - otherwise every hour fails closed forever.
        [Test]
        public void ModelsWithoutPrecipitation_DoNotRequestTheVariable() {
            var model = ForecastModels.All.First(m => m.Id == "meteofrance_seamless");
            var url = OpenMeteoClient.BuildUrl(model, 48.85, 2.35, 3, 1);
            Assert.That(url, Does.Contain("hourly=cloud_cover,cloud_cover_low,cloud_cover_mid,cloud_cover_high&"));
            Assert.That(url, Does.Not.Contain("precipitation_probability"));
        }

        [Test]
        public void Parse_ToleratesMissingPrecipitationArray() {
            var hours = OpenMeteoClient.Parse("{\"hourly\":{\"time\":[1767222000],\"cloud_cover\":[42]}}");
            Assert.That(hours[0].CloudCover, Is.EqualTo(42));
            Assert.That(hours[0].PrecipitationProbability, Is.Null);
        }

        [Test]
        public void CloudOnlyModel_StillClassifiesAndPassesClearRun() {
            var cloudOnly = new ForecastThresholds(20, 20, 80, usePrecipitationProbability: false);
            var start = new DateTime(2026, 9, 17, 20, 0, 0, DateTimeKind.Utc);
            var hours = new List<ForecastHour> { new ForecastHour(start, 5, null), new ForecastHour(start.AddHours(1), 10, null) };
            var snapshot = ForecastSnapshot.Success(start, "meteofrance_seamless", 48.85, 2.35, hours);

            Assert.That(ForecastEvaluator.Classify(hours[0], cloudOnly), Is.EqualTo(SkyState.Clear));
            Assert.That(ForecastEvaluator.EvaluateRun(snapshot, start, 2, cloudOnly).IsClear, Is.True);

            // The same data with precipitation required must fail closed.
            var withPrecip = new ForecastThresholds(20, 20, 80);
            Assert.That(ForecastEvaluator.EvaluateRun(snapshot, start, 2, withPrecip).IsClear, Is.False);
        }
    }
}
