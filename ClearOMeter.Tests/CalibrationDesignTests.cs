using NINA.Plugin.ClearOMeter.Settings;
using NINA.Plugin.ClearOMeter.Sky;
using NUnit.Framework;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace ClearOMeter.Tests {

    // Pieces of the calibration measured on recorded hours, whole days held out. The case for the mapping as a
    // whole is made in ExcessMappingTests, on three years rather than five months; what is left here is the
    // behaviour that only a short, dense record shows - how soon a fresh install can fit, and two nights the
    // all-sky camera settled.
    //
    // Originally this file compared design variants against each other:
    //
    //   1. the clear baseline follows the dew point instead of being one flat number, because a clear sky reads
    //      warmer under damp air and a flat baseline calls a warm humid clear night cloudy;
    //   2. each part of the day gets its own pair of baselines, because the reading drifts colder as the sun
    //      climbs - about 6 degC by mid-afternoon - which a single pair fitted at night cannot follow.
    //
    // Raw accuracy is not the measure. The clear and overcast classes are far from equal in size, so answering
    // "clear" every time already scores 65-79% depending on the metric. Balanced accuracy - the average of the two
    // recalls - has a fixed 50% null and is what the assertions below use.
    //
    // The fixture is one station over one warm season, day and night, coordinates rounded. It says what these
    // changes do to this record; it does not say what a good calibration is everywhere.
    [TestFixture]
    public class CalibrationDesignTests {
        private static readonly string FixturePath = Path.Combine(TestContext.CurrentContext.TestDirectory, "Data", "recorded-days.csv");

        private const double AnchorClear = 10d;
        private const double AnchorOvercast = 90d;

        private static IReadOnlyList<SkyHistoryRecord> Recorded() {
            var rows = File.ReadAllLines(FixturePath).Skip(1)
                .Select(SkyHistoryStore.ParseLine)
                .Where(r => r != null)
                .Select(r => r.WithMetric(CloudCoverMetric.LowMidHalfHigh))
                .Where(r => r.ModelCloudCover.HasValue && !double.IsNaN(r.Sky))
                .ToList();
            Assert.That(rows.Count, Is.GreaterThan(2000), $"not enough recorded hours at {FixturePath}");
            return rows;
        }

        private sealed record Score(double Balanced, double ClearRecall, double OvercastRecall, int Hours) {

            public override string ToString() =>
                $"{Balanced:0.0}% balanced ({ClearRecall:0.0} clear / {OvercastRecall:0.0} overcast, {Hours} hours)";
        }

        // Fit on every day but one, judge the day that was held out, and only on hours the forecast was sure about.
        private static Score Judge(IReadOnlyList<SkyHistoryRecord> rows, SunBand band, bool perBand, bool dewPoint) {
            int clearRight = 0, clearSeen = 0, overcastRight = 0, overcastSeen = 0;
            foreach (var day in rows.Select(r => r.HourStartUtc.Date).Distinct()) {
                var train = rows.Where(r => r.HourStartUtc.Date != day).ToList();
                var test = rows.Where(r => r.HourStartUtc.Date == day && SkyCalibration.BandFor(r.SunAltitude) == band).ToList();
                if (test.Count == 0) {
                    continue;
                }
                var fit = SkyCalibration.Fit(train, AnchorClear, AnchorOvercast, perBand, dewPoint);
                if (!fit.IsValid) {
                    continue;
                }
                foreach (var record in test) {
                    var cover = record.ModelCloudCover.Value;
                    if (cover > AnchorClear && cover < AnchorOvercast) {
                        continue;
                    }
                    var percent = fit.ToPercent(record.Sky, SkyContext.From(record));
                    if (double.IsNaN(percent)) {
                        continue;
                    }
                    if (cover <= AnchorClear) {
                        clearSeen++;
                        if (percent <= 50d) {
                            clearRight++;
                        }
                    } else {
                        overcastSeen++;
                        if (percent > 50d) {
                            overcastRight++;
                        }
                    }
                }
            }
            Assert.That(clearSeen, Is.GreaterThan(9), $"too few clear hours to judge {band}");
            Assert.That(overcastSeen, Is.GreaterThan(9), $"too few overcast hours to judge {band}");
            var clearRecall = 100d * clearRight / clearSeen;
            var overcastRecall = 100d * overcastRight / overcastSeen;
            return new Score((clearRecall + overcastRecall) / 2d, clearRecall, overcastRecall, clearSeen + overcastSeen);
        }

        // Two nights the all-sky keogram shows were clear, and that a flat baseline calls half cloudy because the
        // air was warm and damp. Under the excess mapping both come back towards clear by a wide margin: the
        // baseline knows what a clear sky reads in air that damp, so the reading is no longer surprising.
        //
        // An earlier design rescued one of these and not the other, and that gap was recorded here as a trade
        // taken deliberately. It is no longer a trade.
        [TestCase("2026-08-01", 39d)]
        [TestCase("2026-08-11", 23d)]
        public void AWarmHumidClearNightIsJudgedNoWorse(string night, double expectedGain) {
            var rows = Recorded();
            var date = DateTime.Parse(night + "T00:00:00Z").ToUniversalTime().Date;
            var hours = rows.Where(r => r.HourStartUtc.Date == date && SkyCalibration.BandFor(r.SunAltitude) == SunBand.Night).ToList();
            Assert.That(hours, Is.Not.Empty, $"no dark hours recorded on {night}");

            var train = rows.Where(r => r.HourStartUtc.Date != date).ToList();
            var flat = SkyCalibration.Fit(train, AnchorClear, AnchorOvercast, false, false);
            var proposed = SkyCalibration.Fit(train, AnchorClear, AnchorOvercast, true, true);

            var flatPercent = SkyCalibration.Median(hours.Select(r => flat.ToPercent(r.Sky, SkyContext.From(r))).ToList());
            var proposedPercent = SkyCalibration.Median(hours.Select(r => proposed.ToPercent(r.Sky, SkyContext.From(r))).ToList());
            var gain = flatPercent - proposedPercent;
            TestContext.Out.WriteLine($"{night}: flat says {flatPercent:0}%, proposed says {proposedPercent:0}% ({gain:+0;-0} towards clear)");

            Assert.That(gain, Is.GreaterThan(expectedGain - 8d).And.LessThan(expectedGain + 8d),
                $"{night} should move about {expectedGain:0} points towards clear");
        }

        // What the two changes are worth, band by band, against what the plugin does today: one flat pair of
        // baselines fitted on every recorded hour at once. Daylight gains least - the sun moves a clear reading
        // further than an overcast one, so a pair of baselines can only follow the middle of that - but the gain
        // must not be bought out of the overcast half, which is the half a gate acts on.
        [TestCase(2, 0.20d, 78d)]
        [TestCase(7, 0.80d, 80d)]
        [TestCase(30, 0.95d, 82d)]
        public void AShortHistoryStillFits(int windowDays, double minUsableShare, double minBalanced) {
            var rows = Recorded();
            var days = rows.Select(r => r.HourStartUtc.Date).Distinct().OrderBy(d => d).ToList();
            int usable = 0, tried = 0, clearRight = 0, clearSeen = 0, overcastRight = 0, overcastSeen = 0;

            foreach (var day in days) {
                var train = rows.Where(r => r.HourStartUtc < day && r.HourStartUtc >= day.AddDays(-windowDays)).ToList();
                if (train.Count < 10) {
                    continue;
                }
                tried++;
                var fit = SkyCalibration.Fit(train, AnchorClear, AnchorOvercast);
                if (!fit.IsValid) {
                    continue;
                }
                usable++;
                foreach (var record in rows.Where(r => r.HourStartUtc.Date == day && SkyCalibration.BandFor(r.SunAltitude) == SunBand.Night)) {
                    var cover = record.ModelCloudCover.Value;
                    if (cover > AnchorClear && cover < AnchorOvercast) {
                        continue;
                    }
                    var percent = fit.ToPercent(record.Sky, SkyContext.From(record));
                    if (double.IsNaN(percent)) {
                        continue;
                    }
                    if (cover <= AnchorClear) {
                        clearSeen++;
                        if (percent <= 50d) {
                            clearRight++;
                        }
                    } else {
                        overcastSeen++;
                        if (percent > 50d) {
                            overcastRight++;
                        }
                    }
                }
            }

            Assert.That(tried, Is.GreaterThan(50), "not enough days to judge a rolling window");
            Assert.That(clearSeen, Is.GreaterThan(9));
            Assert.That(overcastSeen, Is.GreaterThan(9));
            var share = (double)usable / tried;
            var balanced = 50d * ((double)clearRight / clearSeen + (double)overcastRight / overcastSeen);
            TestContext.Out.WriteLine($"{windowDays,2} days of history: fits on {share:P0} of {tried} days, "
                + $"then {balanced:0.0}% balanced on {clearSeen + overcastSeen} night hours");

            Assert.That(share, Is.GreaterThan(minUsableShare), $"{windowDays} days of history should usually be enough to fit");
            Assert.That(balanced, Is.GreaterThan(minBalanced), $"a fit from {windowDays} days must still be worth having");
        }

        // With no dew point and no sun altitude - an old record, or a reading taken before the weather device
        // reported humidity - the mapping still has to answer, and answer as it does today.
        [Test]
        public void AReadingWithNoContextStillMaps() {
            var rows = Recorded();
            var fit = SkyCalibration.Fit(rows, AnchorClear, AnchorOvercast, true, true);
            Assert.That(fit.IsValid);

            var bare = fit.ToPercent(-14d);
            Assert.That(bare, Is.Not.NaN, "a reading without context must still map");
            Assert.That(bare, Is.EqualTo(fit.ToPercent(-14d, SkyContext.Unknown)).Within(1e-9));
            Assert.That(bare, Is.InRange(0d, 100d));
        }

        // Diagnostic: what each of the two changes is worth on its own, and together.
        [Test]
        public void TheDewPointIsTheOneFromTheAir() {
            // Magnus, against a worked example: 20 degC at 50% RH gives a dew point near 9.3 degC.
            Assert.That(SkyCalibration.DewPoint(20d, 50d), Is.EqualTo(9.3d).Within(0.2d));
            Assert.That(SkyCalibration.DewPoint(20d, 100d), Is.EqualTo(20d).Within(0.1d));
            Assert.That(SkyCalibration.DewPoint(double.NaN, 50d), Is.NaN);
            Assert.That(SkyCalibration.DewPoint(20d, 0d), Is.NaN);
        }

        [Test]
        public void TheBandsSplitWhereTheReadingMoves() {
            Assert.That(SkyCalibration.BandFor(double.NaN), Is.EqualTo(SunBand.Night), "an unrecorded sun altitude is a night row");
            Assert.That(SkyCalibration.BandFor(-30d), Is.EqualTo(SunBand.Night));
            Assert.That(SkyCalibration.BandFor(-6.1d), Is.EqualTo(SunBand.Night));
            Assert.That(SkyCalibration.BandFor(-3d), Is.EqualTo(SunBand.Twilight));
            Assert.That(SkyCalibration.BandFor(5d), Is.EqualTo(SunBand.LowSun));
            Assert.That(SkyCalibration.BandFor(45d), Is.EqualTo(SunBand.HighSun));
        }
    }
}
