using NINA.Plugin.ClearOMeter.Sky;
using NUnit.Framework;

namespace ClearOMeter.Tests {

    [TestFixture]
    public class CalibrationQualityTests {
        private static readonly DateTime Start = new DateTime(2026, 1, 5, 18, 0, 0, DateTimeKind.Utc);

        // 'trackingStrength' 1.0 = the sensor follows the sky faithfully, 0.0 = its reading is unrelated to the sky.
        private static List<SkyHistoryRecord> History(int hours, double trackingStrength, double noise, int seed = 7) {
            var random = new Random(seed);
            var records = new List<SkyHistoryRecord>();
            for (var i = 0; i < hours; i++) {
                var ambient = -2 + (i * 0.12) + (random.NextDouble() * 2);
                var humidity = 30 + ((i * 13) % 55) + (random.NextDouble() * 4);
                var overcast = i % 3 == 0;
                var trueSky = overcast ? -4 : -35 + (0.18 * humidity);
                var unrelated = -16 + (random.NextDouble() * 4);
                var sky = (trackingStrength * trueSky) + ((1 - trackingStrength) * unrelated) + ((random.NextDouble() - 0.5) * noise);
                records.Add(new SkyHistoryRecord {
                    HourStartUtc = Start.AddHours(i),
                    Sky = sky,
                    Ambient = ambient,
                    Humidity = humidity,
                    SampleCount = 340,
                    ModelCloudCover = overcast ? 95 + random.Next(0, 6) : random.Next(0, 8),
                    LabelResolved = true
                });
            }
            return records;
        }

        [Test]
        public void SensorThatTracksTheSky_ScoresGood() {
            var quality = SkyCalibrationQualityCheck.Evaluate(History(200, trackingStrength: 1.0, noise: 2.0), 20, 80);
            TestContext.Progress.WriteLine(quality.Summary);
            Assert.That(quality.Verdict, Is.EqualTo(CalibrationVerdict.Good));
            Assert.That(quality.Accuracy, Is.GreaterThan(0.85));
            Assert.That(quality.SeparationToNoise, Is.GreaterThan(4));
        }

        [Test]
        public void SensorUnrelatedToTheSky_ScoresPoor() {
            var quality = SkyCalibrationQualityCheck.Evaluate(History(200, trackingStrength: 0.0, noise: 2.0), 20, 80);
            TestContext.Progress.WriteLine(quality.Summary);
            Assert.That(quality.Verdict, Is.EqualTo(CalibrationVerdict.Poor), "a useless sensor must not be reported as calibrated");
        }

        [Test]
        public void VeryNoisySensor_IsNotReportedAsGood() {
            var quality = SkyCalibrationQualityCheck.Evaluate(History(200, trackingStrength: 1.0, noise: 26.0), 20, 80);
            TestContext.Progress.WriteLine(quality.Summary);
            Assert.That(quality.Verdict, Is.Not.EqualTo(CalibrationVerdict.Good));
        }

        private static List<SkyHistoryRecord> Hours(int hours, Func<int, double> sun) {
            return Enumerable.Range(0, hours).Select(i => {
                var overcast = i % 3 == 0;
                var partCloudy = !overcast && i % 6 == 1;
                var wobble = (((i * 7) % 5) - 2) * 0.4;
                return new SkyHistoryRecord {
                    HourStartUtc = Start.AddHours(i),
                    Sky = (overcast ? -5 : partCloudy ? -15 : -25) + wobble,
                    Ambient = 5,
                    Humidity = 70,
                    SunAltitude = sun(i),
                    SampleCount = 340,
                    ModelCloudCover = overcast ? 97 : partCloudy ? 40 : 3,
                    LabelResolved = true
                };
            }).ToList();
        }

        [Test]
        public void PartCloudyHoursUnderAGenerousClearThresholdAreNotScored() {
            var generous = SkyCalibrationQualityCheck.Evaluate(Hours(240, i => -30), 50, 80);
            var strict = SkyCalibrationQualityCheck.Evaluate(Hours(240, i => -30), 20, 80);
            TestContext.Progress.WriteLine(generous.Summary);
            Assert.That(generous.Verdict, Is.EqualTo(CalibrationVerdict.Good), "a part-cloudy hour reading Cloudy is right, not a miss");
            Assert.That(generous.TestedHours, Is.EqualTo(strict.TestedHours), "the same confident hours are scored whatever the imaging threshold");
        }

        [Test]
        public void OnlyNightHoursAreScored() {
            var quality = SkyCalibrationQualityCheck.Evaluate(Hours(240, i => 30), 20, 80);
            TestContext.Progress.WriteLine(quality.Summary);
            Assert.That(quality.Verdict, Is.EqualTo(CalibrationVerdict.NotEnoughData));
            Assert.That(quality.TestedHours, Is.Zero);
        }

        [Test]
        public void ShortHistory_SaysItCannotJudgeYet() {
            var quality = SkyCalibrationQualityCheck.Evaluate(History(40, trackingStrength: 1.0, noise: 2.0), 20, 80);
            TestContext.Progress.WriteLine(quality.Summary);
            Assert.That(quality.Verdict, Is.EqualTo(CalibrationVerdict.NotEnoughData));
            Assert.That(quality.Headline, Does.Contain("Not enough history"));
            Assert.That(quality.Accuracy, Is.NaN, "no accuracy until the check scores");
        }
    }
}
