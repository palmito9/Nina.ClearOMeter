using NINA.Plugin.ClearOMeter.Notifications;
using NUnit.Framework;

namespace ClearOMeter.Tests {

    [TestFixture]
    public class ConditionsReportTests {

        private static ConditionsData Full() {
            return new ConditionsData {
                SunAltitude = 35,
                MoonIllumination = 0.481,
                MoonAltitude = 2.4,
                MoonRising = true,
                MoonWaxing = false,
                SkyQuality = 19.37,
                CloudCover = 2.83,
                SkyTemperature = -14,
                Temperature = 12,
                DewPoint = -1.5,
                Humidity = 50,
                WindSpeed = 5.3 / 3.6,
                WindGust = 16.1 / 3.6
            };
        }

        [Test]
        public void MatchesTheEstablishedLayout() {
            var line = ConditionsReport.Format(Full());
            TestContext.Progress.WriteLine(line);

            Assert.That(line, Does.Contain("\u2600\ufe0f `35\u00b0`"));
            Assert.That(line, Does.Contain("`48.1% \u21912.4\u00b0`"), "illumination with the rising arrow and altitude");
            Assert.That(line, Does.Contain("\ud83d\udca1 `19.37mag/arcsec\u00b2`"));
            Assert.That(line, Does.Contain("\u2601\ufe0f `2.83%  \ud83c\udf21\ufe0f-14\u00b0C`"));
            Assert.That(line, Does.Contain("`12\u00b0C \ud83d\udd3a13.5\u00b0C`"));
            Assert.That(line, Does.Contain("\ud83d\udca7 `50%`"));
            Assert.That(line, Does.Contain("\ud83d\udea9 `5.3km/h \ud83c\udf2a\ufe0f16.1km/h`"), "wind converted from m/s to km/h");
            Assert.That(line.Split(new[] { ConditionsReport.Separator }, System.StringSplitOptions.None), Has.Length.EqualTo(5));
        }

        [Test]
        public void SunIsHiddenOnceAstronomicalNightBegins() {
            var night = Full();
            Assert.That(ConditionsReport.Format(night with { SunAltitude = -17.9 }), Does.Contain("\u2600\ufe0f"));
            Assert.That(ConditionsReport.Format(night with { SunAltitude = -18.1 }), Does.Not.Contain("\u2600\ufe0f"));
        }

        [TestCase(0.05, true, "\ud83c\udf11")]
        [TestCase(0.30, true, "\ud83c\udf12")]
        [TestCase(0.30, false, "\ud83c\udf18")]
        [TestCase(0.50, true, "\ud83c\udf13")]
        [TestCase(0.50, false, "\ud83c\udf17")]
        [TestCase(0.80, true, "\ud83c\udf14")]
        [TestCase(0.80, false, "\ud83c\udf16")]
        [TestCase(0.95, false, "\ud83c\udf15")]
        public void MoonIconFollowsIlluminationAndDirection(double illumination, bool waxing, string expected) {
            Assert.That(ConditionsReport.MoonIcon(illumination, waxing), Is.EqualTo(expected));
        }

        [Test]
        public void MissingReadingsAreLeftOutRatherThanPrintedEmpty() {
            var sparse = new ConditionsData { SunAltitude = -30, MoonIllumination = 0.5, MoonWaxing = true };
            var line = ConditionsReport.Format(sparse);
            TestContext.Progress.WriteLine(line);

            Assert.That(line, Does.Not.Contain("\u2601\ufe0f"), "no weather device, no cloud section");
            Assert.That(line, Does.Not.Contain("\ud83d\udca7"));
            Assert.That(line, Does.Not.Contain("\ud83d\udea9"));
            Assert.That(line, Does.Not.Contain("NaN"));
            Assert.That(line, Does.StartWith("\ud83c\udf13"), "the moon is all that is left");
        }

        [Test]
        public void NoDataAtAllYieldsAnEmptyLineRatherThanJunk() {
            Assert.That(ConditionsReport.Format(new ConditionsData()), Is.Empty);
        }
    }
}
