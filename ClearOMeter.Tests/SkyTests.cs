using NINA.Plugin.ClearOMeter.DarkTime;
using NINA.Plugin.ClearOMeter.Settings;
using NINA.Plugin.ClearOMeter.Sky;
using NUnit.Framework;

namespace ClearOMeter.Tests {

    // The sky state is the live reading, classified against the two percentages. The forecast used to get a vote
    // through a set of blending rules; it no longer does, and those rules are gone rather than left unread.
    [TestFixture]
    public class SkyClassificationTests {

        [TestCase(0d, SkyState.Clear)]
        [TestCase(20d, SkyState.Clear)]
        [TestCase(21d, SkyState.Cloudy)]
        [TestCase(79d, SkyState.Cloudy)]
        [TestCase(80d, SkyState.Overcast)]
        [TestCase(100d, SkyState.Overcast)]
        public void AReadingIsClassifiedByTheTwoThresholdsAlone(double percent, SkyState expected) {
            Assert.That(SkyStateBlender.Classify(percent, 20, 80), Is.EqualTo(expected));
        }

        [Test]
        public void AReadingComingBackIsPublishedAtOnce() {
            var debouncer = new SkyStateDebouncer(3);

            Assert.That(debouncer.Push(SkyState.Clear), Is.EqualTo(SkyState.Clear), "the first reading of all");
            Assert.That(debouncer.Push(SkyState.Unknown), Is.EqualTo(SkyState.Unknown), "losing it, at once");

            // And getting it back, at once: three evaluations of waiting bought nothing, since there was no other
            // known state for this one to be flapping against.
            Assert.That(debouncer.Push(SkyState.Clear), Is.EqualTo(SkyState.Clear));
        }

        [Test]
        public void AChangeBetweenKnownStatesStillHasToBeAgreedOn() {
            var debouncer = new SkyStateDebouncer(3);
            debouncer.Push(SkyState.Clear);

            Assert.That(debouncer.Push(SkyState.Cloudy), Is.EqualTo(SkyState.Clear), "one reading is not enough");
            Assert.That(debouncer.Push(SkyState.Cloudy), Is.EqualTo(SkyState.Clear));
            Assert.That(debouncer.Push(SkyState.Cloudy), Is.EqualTo(SkyState.Cloudy), "three in a row is");
        }

        [Test]
        public void TheBlockLabelReadsTemperatureThenCoverThenState() {
            // Each part is dropped when there is nothing to say - a cloud-cover device reports no temperature - so
            // the state is the last word and never the only one without reason.
            Assert.That(SkyStateService.SummariseLive(-11.4, 0, double.NaN, SkyState.Clear), Is.EqualTo("-11.4°C · 0% · Clear"));
            Assert.That(SkyStateService.SummariseLive(double.NaN, 50, double.NaN, SkyState.Cloudy), Is.EqualTo("50% · Cloudy"));
            Assert.That(SkyStateService.SummariseLive(double.NaN, double.NaN, double.NaN, SkyState.Unknown), Is.EqualTo("Unknown"));
        }

        [Test]
        public void ASkyTemperatureIsLabelledByHowFarItSitsAboveClear() {
            Assert.That(SkyStateService.SummariseLive(-11.4, double.NaN, 1.24, SkyState.Clear), Is.EqualTo("-11.4°C · 1.2° above clear · Clear"));
            Assert.That(SkyStateService.SummariseLive(-19.0, double.NaN, -1.26, SkyState.Clear), Is.EqualTo("-19.0°C · 1.3° below clear · Clear"));
            Assert.That(SkyStateService.SummariseLive(-6.0, double.NaN, 9.0, SkyState.Overcast), Is.EqualTo("-6.0°C · 9.0° above clear · Overcast"));
            Assert.That(SkyStateService.SummariseLive(-14.2, double.NaN, double.NaN, SkyState.Cloudy), Is.EqualTo("-14.2°C · Cloudy"),
                "the manual pair has no clear baseline to measure from");
        }

        [TestCase(-20d, SkyState.Clear)]
        [TestCase(-15.5d, SkyState.Clear)]
        [TestCase(-15.4d, SkyState.Cloudy)]
        [TestCase(-12.1d, SkyState.Cloudy)]
        [TestCase(-12d, SkyState.Overcast)]
        [TestCase(-3d, SkyState.Overcast)]
        public void ASkyTemperatureIsClassifiedByItsTwoLimits(double sky, SkyState expected) {
            Assert.That(SkyStateBlender.ClassifyTemperature(sky, -15.5, -12, SkyState.Unknown), Is.EqualTo(expected));
        }

        [Test]
        public void ALimitHasToBeCrossedByTheHysteresisToChangeTheState() {
            var h = SkyStateBlender.Hysteresis;
            Assert.That(SkyStateBlender.ClassifyTemperature(-15.5 + h, -15.5, -12, SkyState.Clear), Is.EqualTo(SkyState.Clear), "clear holds up to the limit and the margin");
            Assert.That(SkyStateBlender.ClassifyTemperature(-15.4 + h, -15.5, -12, SkyState.Clear), Is.EqualTo(SkyState.Cloudy));
            Assert.That(SkyStateBlender.ClassifyTemperature(-15.5, -15.5, -12, SkyState.Cloudy), Is.EqualTo(SkyState.Cloudy), "and comes back only below the limit and the margin");
            Assert.That(SkyStateBlender.ClassifyTemperature(-15.5 - h, -15.5, -12, SkyState.Cloudy), Is.EqualTo(SkyState.Clear));
            Assert.That(SkyStateBlender.ClassifyTemperature(-12 - h, -15.5, -12, SkyState.Overcast), Is.EqualTo(SkyState.Overcast));
            Assert.That(SkyStateBlender.ClassifyTemperature(-12, -15.5, -12, SkyState.Cloudy), Is.EqualTo(SkyState.Cloudy));
            Assert.That(SkyStateBlender.ClassifyTemperature(-12 + h, -15.5, -12, SkyState.Cloudy), Is.EqualTo(SkyState.Overcast));
        }

        [Test]
        public void NoReadingOrNoLimitsIsUnknown() {
            Assert.That(SkyStateBlender.ClassifyTemperature(double.NaN, -15.5, -12, SkyState.Clear), Is.EqualTo(SkyState.Unknown));
            Assert.That(SkyStateBlender.ClassifyTemperature(-20, double.NaN, double.NaN, SkyState.Clear), Is.EqualTo(SkyState.Unknown));
        }

        [Test]
        public void NoReadingIsUnknown() {
            // Fail closed: without a reading there is no state, and a loop waiting on one ends rather than carrying
            // on with the last thing it saw.
            Assert.That(SkyStateBlender.Classify(double.NaN, 20, 80), Is.EqualTo(SkyState.Unknown));
        }

        [Test]
        public void TheThresholdsThemselvesCountAsTheBetterState() {
            Assert.That(SkyStateBlender.Classify(20, 20, 80), Is.EqualTo(SkyState.Clear), "exactly at clear is clear");
            Assert.That(SkyStateBlender.Classify(80, 20, 80), Is.EqualTo(SkyState.Overcast), "exactly at overcast is overcast");
        }
    }

    [TestFixture]
    public class SkyCalibrationTests {
        private const double AnchorClear = 10d;
        private const double AnchorOvercast = 90d;
        private static readonly DateTime Base = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        // Hours whose sky reading is a function of one condition, given here as ambient for readability; the
        // station's humidity is spread across its range so a fit against it is possible where a test wants one.
        private static IEnumerable<SkyHistoryRecord> Synthetic(int perAnchor, Func<double, double> clear, Func<double, double> overcast, double ambientFrom, double ambientTo, bool humidity = false) {
            var hour = 0;
            for (var i = 0; i < perAnchor; i++) {
                var ta = ambientFrom + ((ambientTo - ambientFrom) * i / Math.Max(1, perAnchor - 1));
                var rh = humidity ? 20 + (60d * i / Math.Max(1, perAnchor - 1)) : double.NaN;
                yield return new SkyHistoryRecord { HourStartUtc = Base.AddHours(hour++), Ambient = ta, Humidity = rh, Sky = clear(ta), ModelCloudCover = 3, LabelResolved = true };
                yield return new SkyHistoryRecord { HourStartUtc = Base.AddHours(hour++), Ambient = ta, Humidity = rh, Sky = overcast(ta), ModelCloudCover = 97, LabelResolved = true };
                yield return new SkyHistoryRecord { HourStartUtc = Base.AddHours(hour++), Ambient = ta, Humidity = rh, Sky = -100, ModelCloudCover = 60, LabelResolved = true };
            }
        }

        // Each class gets the median of its own readings, and a reading is read as where it falls between them.
        [Test]
        public void Fit_FitsAFlatThresholdPerClass() {
            var fit = SkyCalibration.Fit(Synthetic(30, ta => -25, ta => -5, 0, 20), AnchorClear, AnchorOvercast);

            Assert.That(fit.IsValid, Is.True, fit.Status);
            Assert.That(fit.ClearBaseline(), Is.EqualTo(-25).Within(0.5));
            Assert.That(fit.OvercastBaseline(), Is.EqualTo(-5).Within(0.5));
            Assert.That(fit.ToPercent(-15), Is.EqualTo(50).Within(3));
        }

        [Test]
        public void Fit_NotEnoughAnchors_IsUncalibratedWithCounts() {
            var result = SkyCalibration.Fit(Synthetic(4, ta => -25, ta => -3, -5, 15), AnchorClear, AnchorOvercast);
            Assert.That(result.IsValid, Is.False);
            Assert.That(result.Status, Does.Contain("4/5 clear"));
        }

        // The middling hours - where the model is unsure - teach the fit nothing, whatever the sensor read.
        [Test]
        public void Fit_IgnoresMiddlingHours() {
            var records = Synthetic(40, ta => -25, ta => -5, -5, 20).ToList();
            var result = SkyCalibration.Fit(records, AnchorClear, AnchorOvercast);

            Assert.That(result.IsValid, Is.True);
            Assert.That(result.ClearBaseline(), Is.EqualTo(-25).Within(1e-6), "not dragged towards the -100 hours");
            Assert.That(result.OvercastBaseline(), Is.EqualTo(-5).Within(1e-6));
            Assert.That(result.ToPercent(-15), Is.EqualTo(50).Within(1e-6));
            Assert.That(result.ToPercent(-40), Is.EqualTo(0));
        }

        [Test]
        public void Fit_OverlappingBaselines_IsInvalid() {
            var result = SkyCalibration.Fit(Synthetic(30, ta => -10, ta => -9, 0, 5), AnchorClear, AnchorOvercast);
            Assert.That(result.IsValid, Is.False);
            Assert.That(result.Status, Does.Contain("Inconsistent"));
        }

        private static IEnumerable<SkyHistoryRecord> Recent(int clear, double clearSky, int overcast, double overcastSky) {
            var start = Base.AddDays(60);
            for (var i = 0; i < clear; i++) {
                yield return new SkyHistoryRecord { HourStartUtc = start.AddHours(i), Ambient = 2, Humidity = double.NaN, Sky = clearSky, ModelCloudCover = 3, LabelResolved = true };
            }
            for (var i = 0; i < overcast; i++) {
                yield return new SkyHistoryRecord { HourStartUtc = start.AddHours(clear + i), Ambient = 2, Humidity = double.NaN, Sky = overcastSky, ModelCloudCover = 97, LabelResolved = true };
            }
        }

        [Test]
        public void Fit_AHandfulOfRecentHoursDoesNotOutweighTheRecordBehindThem() {
            var records = Synthetic(30, ta => -25, ta => -5, 0, 20).Concat(Recent(7, -18, 6, -17)).ToList();
            var fit = SkyCalibration.Fit(records, AnchorClear, AnchorOvercast);

            Assert.That(fit.IsValid, Is.True, fit.Status);
            Assert.That(fit.ClearSamples, Is.EqualTo(37), "the older hours are fitted along with the recent ones");
            Assert.That(fit.ClearBaseline(), Is.EqualTo(-25).Within(1e-6));
            Assert.That(fit.OvercastBaseline(), Is.EqualTo(-5).Within(1e-6));
        }

        [Test]
        public void Fit_ARecentWindowWithEnoughHoursIsStillPreferred() {
            var records = Synthetic(30, ta => -25, ta => -5, 0, 20).Concat(Recent(20, -20, 20, -2)).ToList();
            var fit = SkyCalibration.Fit(records, AnchorClear, AnchorOvercast);

            Assert.That(fit.IsValid, Is.True, fit.Status);
            Assert.That(fit.ClearSamples, Is.EqualTo(20), "only the last 45 days");
            Assert.That(fit.ClearBaseline(), Is.EqualTo(-20).Within(1e-6));
            Assert.That(fit.OvercastBaseline(), Is.EqualTo(-2).Within(1e-6));
        }

        [Test]
        public void ClearEndsAFixedDistanceAboveTheClearBaseline() {
            var fit = SkyCalibration.Fit(Synthetic(30, ta => -25, ta => -5, 0, 20), AnchorClear, AnchorOvercast);
            var (clearTo, overcastFrom) = fit.Boundaries(SkyContext.Unknown);
            Assert.That(clearTo, Is.EqualTo(-25d + SkyCalibration.ClearExcess).Within(1e-6));
            Assert.That(overcastFrom, Is.EqualTo(-15d).Within(1e-6), "half of a 20 degree gap");

            var narrow = SkyCalibration.Fit(Synthetic(30, ta => -25, ta => -15, 0, 20), AnchorClear, AnchorOvercast);
            Assert.That(narrow.Boundaries(SkyContext.Unknown).OvercastFrom, Is.EqualTo(-25d + SkyCalibration.MinOvercastExcess).Within(1e-6),
                "never closer to clear than the minimum");

            var thin = SkyCalibration.Fit(Synthetic(4, ta => -25, ta => -5, 0, 20), AnchorClear, AnchorOvercast);
            Assert.That(double.IsNaN(thin.Boundaries(SkyContext.Unknown).ClearTo), Is.True, "no fit, no limits");
        }

        [Test]
        public void TheManualPairIsUsedAsTypedInDegrees() {
            Assert.That(new ManualSkyMapping(-20, -5).Boundaries(SkyContext.Unknown), Is.EqualTo((-20d, -5d)));
            var crossed = new ManualSkyMapping(-5, -20).Boundaries(SkyContext.Unknown);
            Assert.That(double.IsNaN(crossed.ClearTo) && double.IsNaN(crossed.OvercastFrom), Is.True, "a pair the wrong way round decides nothing");
            Assert.That(new ManualSkyMapping(-20, -5).Excess(-10, SkyContext.Unknown), Is.NaN);
        }

        [Test]
        public void ManualMapping_IsLinearAndClamped() {
            var m = new ManualSkyMapping(-20, -5);
            Assert.That(m.ToPercent(-20), Is.EqualTo(0));
            Assert.That(m.ToPercent(-12.5), Is.EqualTo(50));
            Assert.That(m.ToPercent(10), Is.EqualTo(100));
        }
    }

    [TestFixture]
    public class SkyHistoryStoreTests {
        private const double AnchorClear = 10d;
        private static readonly DateTime Base = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        [Test]
        public void Csv_RoundTrip() {
            var r = new SkyHistoryRecord {
                HourStartUtc = new DateTime(2026, 9, 17, 22, 0, 0, DateTimeKind.Utc),
                Latitude = 46.52, Longitude = 6.63, Sky = -18.25, Ambient = 9.5, Humidity = double.NaN,
                SampleCount = 340, SunAltitude = -21.4, Model = "meteoswiss_icon_seamless",
                CloudTotal = 100, CloudLow = 0, CloudMid = null, CloudHigh = 100, LabelResolved = true
            };
            var back = SkyHistoryStore.ParseLine(SkyHistoryStore.FormatLine(r));
            Assert.That(back.HourStartUtc, Is.EqualTo(r.HourStartUtc));
            Assert.That(back.HourStartUtc.Kind, Is.EqualTo(DateTimeKind.Utc));
            Assert.That(back.Sky, Is.EqualTo(r.Sky));
            Assert.That(double.IsNaN(back.Humidity), Is.True);
            Assert.That(back.SunAltitude, Is.EqualTo(-21.4));
            Assert.That(back.Model, Is.EqualTo("meteoswiss_icon_seamless"));
            Assert.That(back.CloudTotal, Is.EqualTo(100));
            Assert.That(back.CloudLow, Is.EqualTo(0));
            Assert.That(back.CloudMid, Is.Null);
            Assert.That(back.CloudHigh, Is.EqualTo(100));
            Assert.That(back.LabelResolved, Is.True);
        }

        // Last night at the site: all of the model's cloud was high cirrus, which the sensor barely sees.
        [Test]
        public void TheMetricIsAppliedToTheStoredLayers() {
            var r = new SkyHistoryRecord { CloudTotal = 100, CloudLow = 0, CloudMid = 0, CloudHigh = 100 };
            Assert.That(r.CloudFor(CloudCoverMetric.ModelTotal), Is.EqualTo(100));
            Assert.That(r.CloudFor(CloudCoverMetric.LowAndMid), Is.EqualTo(0));
            Assert.That(r.WithMetric(CloudCoverMetric.LowAndMid).ModelCloudCover, Is.EqualTo(0));
        }

        [Test]
        public void ALegacyRowKeepsItsLabelAsAFallbackAndIsQueuedForRelabelling() {
            var back = SkyHistoryStore.ParseLine("2026-09-20T20:00:00Z,46.526,6.589639,-14.6,19.7,44.522,1137,100,1");
            Assert.That(back.LabelResolved, Is.False);
            Assert.That(back.HasModelCloud, Is.False);
            Assert.That(back.CloudFor(CloudCoverMetric.LowAndMid), Is.EqualTo(100));
            Assert.That(back.IsNight, Is.True);
        }

        // Every recorded hour is fitted on. A filter used to drop hours above the temperature where a clear sky
        // started reading warmer with the air - which on a single September looked like the sensor's correction
        // giving way, and across three years turned out to be the seasons. It fired at -2 degC and kept 129 hours
        // of 18,126.
        [Test]
        public void EveryRecordedHourIsFittedOn() {
            var rows = new[] {
                new SkyHistoryRecord { HourStartUtc = Base, Ambient = -5, Sky = -25, CloudTotal = 0, LabelResolved = true },
                new SkyHistoryRecord { HourStartUtc = Base.AddHours(1), Ambient = 12, Sky = -18, CloudTotal = 0, LabelResolved = true },
                new SkyHistoryRecord { HourStartUtc = Base.AddHours(2), Ambient = 30, Sky = -11, CloudTotal = 0, LabelResolved = true },
            };

            var used = SkyHistorySelection.ForCalibration(rows, CloudCoverMetric.ModelTotal);

            Assert.That(used, Has.Count.EqualTo(3), "a clear sky warming with the air is the season, not a fault");
            Assert.That(used.Select(r => r.ModelCloudCover), Is.All.EqualTo(0), "and the metric is applied to each");
        }

        // Changing what an anchor is refits on the spot: pressing the button to see the effect of a threshold is what
        // made it look as though nothing had happened.
        [TestCase("CloudMetric", false)]
        [TestCase("MaxCloudCoverPercent", true)]
        [TestCase("OvercastCloudCoverPercent", true)]
        [TestCase("NotifyIntervalSeconds", false)]
        [TestCase("ManualSkyClearAt", false)]
        public void TheFitFollowsTheSettingsItIsBuiltFrom(string property, bool refits) {
            Assert.That(SkyStateService.AffectsCalibration(property), Is.EqualTo(refits));
        }

        [Test]
        public void Store_PersistsAcrossInstances() {
            var path = Path.Combine(Path.GetTempPath(), "clearometer-test-" + Guid.NewGuid(), "sky-history.csv");
            try {
                var store = new SkyHistoryStore(path);
                store.Add(new SkyHistoryRecord { HourStartUtc = new DateTime(2026, 9, 17, 22, 0, 0, DateTimeKind.Utc), Sky = -20, Ambient = 10, SampleCount = 30 });
                Assert.That(new SkyHistoryStore(path).Snapshot(), Has.Count.EqualTo(1));
            } finally {
                Directory.Delete(Path.GetDirectoryName(path), true);
            }
        }
    }

    [TestFixture]
    public class LiveSkyMonitorTests {

        [Test]
        public void LowerMedian_KeepsDiscreteValues() {
            Assert.That(LiveSkyMonitor.LowerMedian(new[] { 0d, 50d, 50d, 0d }), Is.EqualTo(0d));
            Assert.That(LiveSkyMonitor.LowerMedian(new[] { 100d, 50d, double.NaN }), Is.EqualTo(50d));
        }
    }

    [TestFixture]
    public class DarkWindowTests {

        [Test]
        public void PickNight_HoldsTheNightJustEndedUntilTheAfternoon() {
            var lastNight = new DarkWindow(new DateTime(2026, 9, 18, 20, 9, 0), new DateTime(2026, 9, 19, 6, 46, 0));
            var tonight = new DarkWindow(new DateTime(2026, 9, 19, 20, 7, 0), new DateTime(2026, 9, 20, 6, 47, 0));
            var windows = new[] { lastNight, tonight };

            // While it is dark, the night in progress.
            Assert.That(DarkTimeCalculator.PickNight(windows, new DateTime(2026, 9, 19, 3, 0, 0)), Is.EqualTo(lastNight));

            // And still that night for hours after dawn. A report sent as the sky lightens describes the night just
            // spent: switching to the next one at first light redrew the whole strip mid-session.
            Assert.That(DarkTimeCalculator.PickNight(windows, new DateTime(2026, 9, 19, 6, 48, 0)), Is.EqualTo(lastNight));
            Assert.That(DarkTimeCalculator.PickNight(windows, new DateTime(2026, 9, 19, 11, 0, 0)), Is.EqualTo(lastNight));

            // By the afternoon the night worth reporting on is the one coming.
            Assert.That(DarkTimeCalculator.PickNight(windows, new DateTime(2026, 9, 19, 16, 0, 0)), Is.EqualTo(tonight));
            Assert.That(DarkTimeCalculator.PickNight(windows, new DateTime(2026, 9, 18, 12, 0, 0)), Is.EqualTo(lastNight),
                "and before dusk it is the night about to start");
            Assert.That(DarkTimeCalculator.PickNight(new DarkWindow[0], DateTime.Now), Is.Null);
        }

        [Test]
        public void PickNight_TurnsOverAtSunriseRatherThanAtDawn() {
            var lastNight = new DarkWindow(new DateTime(2026, 9, 18, 20, 9, 0), new DateTime(2026, 9, 19, 6, 46, 0));
            var tonight = new DarkWindow(new DateTime(2026, 9, 19, 20, 7, 0), new DateTime(2026, 9, 20, 6, 47, 0));
            var windows = new[] { lastNight, tonight };
            var sunrise = new DateTime(2026, 9, 19, 7, 17, 0);

            // Civil dawn at 06:46 ends the dark window, but the day has not turned over until the sun is up.
            Assert.That(DarkTimeCalculator.PickNight(windows, new DateTime(2026, 9, 19, 6, 48, 0), _ => sunrise),
                Is.EqualTo(lastNight));
            Assert.That(DarkTimeCalculator.PickNight(windows, new DateTime(2026, 9, 19, 7, 16, 0), _ => sunrise),
                Is.EqualTo(lastNight));

            // From sunrise on, the night worth reporting on is the one coming - not hours later on a grace period
            // of this plugin's own invention.
            Assert.That(DarkTimeCalculator.PickNight(windows, new DateTime(2026, 9, 19, 7, 17, 0), _ => sunrise),
                Is.EqualTo(tonight));
            Assert.That(DarkTimeCalculator.PickNight(windows, new DateTime(2026, 9, 19, 12, 10, 0), _ => sunrise),
                Is.EqualTo(tonight));

            // Polar summer or polar night: no sunrise to turn over at, so the fixed grace period applies instead -
            // six hours past the end of the window rather than the sunrise that never comes.
            Assert.That(DarkTimeCalculator.PickNight(windows, new DateTime(2026, 9, 19, 8, 0, 0), _ => null),
                Is.EqualTo(lastNight));
            Assert.That(DarkTimeCalculator.PickNight(windows, new DateTime(2026, 9, 19, 12, 10, 0), _ => null),
                Is.EqualTo(lastNight), "still inside the six hours");
            Assert.That(DarkTimeCalculator.PickNight(windows, new DateTime(2026, 9, 19, 13, 0, 0), _ => null),
                Is.EqualTo(tonight), "and past them");
        }

        [Test]
        public void Merge_JoinsContiguousAndOverlappingWindows() {
            var d = new DateTime(2026, 6, 20, 12, 0, 0);
            var merged = DarkTimeCalculator.Merge(new[] {
                new DarkWindow(d.AddHours(10), d.AddHours(15)),
                new DarkWindow(d.AddHours(15), d.AddHours(24)),
                new DarkWindow(d.AddHours(34), d.AddHours(39)),
                new DarkWindow(d.AddHours(20), d.AddHours(22))
            });
            Assert.That(merged, Has.Count.EqualTo(2));
            Assert.That(merged[0].Start, Is.EqualTo(d.AddHours(10)));
            Assert.That(merged[0].End, Is.EqualTo(d.AddHours(24)));
        }
    }
}
