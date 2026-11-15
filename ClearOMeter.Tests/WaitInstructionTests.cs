using NINA.Plugin.ClearOMeter.Forecast;
using NINA.Plugin.ClearOMeter.Notifications;
using NINA.Plugin.ClearOMeter.Sequencer;
using NINA.Plugin.ClearOMeter.Settings;
using NUnit.Framework;
using System.Collections.Generic;
using System.Linq;

namespace ClearOMeter.Tests {

    [TestFixture]
    public class WaitReleaseTimeTests {
        private static readonly DateTime RunStart = new DateTime(2026, 9, 18, 22, 0, 0, DateTimeKind.Local);

        // The wait either ends as soon as the run is found, or at the run's own start shifted by the offset.
        [Test]
        public void ImmediateModeIgnoresTheOffset() {
            Assert.That(WaitForClearForecast.ReleaseTimeFor(RunStart, WaitUntil.ForecastClear, -30), Is.EqualTo(RunStart));
        }

        [TestCase(-20)]
        [TestCase(0)]
        [TestCase(15)]
        public void ClearTimeModeAppliesTheOffset(int offset) {
            Assert.That(WaitForClearForecast.ReleaseTimeFor(RunStart, WaitUntil.ForecastClearTime, offset),
                Is.EqualTo(RunStart.AddMinutes(offset)));
        }

        [Test]
        public void ANegativeOffsetReleasesBeforeTheCloudsClear() {
            var release = WaitForClearForecast.ReleaseTimeFor(RunStart, WaitUntil.ForecastClearTime, -20);
            Assert.That(release, Is.LessThan(RunStart), "cooldown and slewing can start ahead of the clear window");
        }

        [Test]
        public void NotClearCoversEveryStateThatIsNotAPositiveClearReading() {
            // Unknown has to keep the loop running: a lost reading is not evidence of good weather.
            Assert.That(LoopWhileNotClear.IsNotClear(SkyState.Clear), Is.False);
            Assert.That(LoopWhileNotClear.IsNotClear(SkyState.Cloudy), Is.True);
            Assert.That(LoopWhileNotClear.IsNotClear(SkyState.Overcast), Is.True);
            Assert.That(LoopWhileNotClear.IsNotClear(SkyState.Unknown), Is.True);

            // Every state is covered, so a new one added later cannot silently fall outside the rule.
            foreach (SkyState state in Enum.GetValues(typeof(SkyState))) {
                Assert.That(LoopWhileNotClear.IsNotClear(state), Is.EqualTo(state != SkyState.Clear), state.ToString());
            }
        }

        [Test]
        public void TheTwoWaitsAnnounceThemselvesDistinctly() {
            Assert.That(WaitUntilClear.WaitBanner, Is.EqualTo("⏰ WAIT UNTIL CLEAR"));
            Assert.That(WaitForClearForecast.WaitBanner, Is.EqualTo("⏰ WAIT UNTIL CLEAR FORECAST"));
            Assert.That(WaitUntilClear.WaitBanner, Is.Not.EqualTo(WaitForClearForecast.WaitBanner));
        }

        [Test]
        public void ATimeFromASourceCarriesThatSourceAndItsOffset() {
            Assert.That(WaitForTimeNotifying.SourceOf("Nautical Dusk", true, -60), Is.EqualTo("Nautical Dusk - 60m"));
            Assert.That(WaitForTimeNotifying.SourceOf("Nautical Dusk", true, 30), Is.EqualTo("Nautical Dusk + 30m"));
            Assert.That(WaitForTimeNotifying.SourceOf("Dusk", true, 0), Is.EqualTo("Dusk"), "no offset, nothing to say about one");

            // A plain time explains itself, so there is no source to name.
            Assert.That(WaitForTimeNotifying.SourceOf("Time", false, -60), Is.Empty);
            Assert.That(WaitForTimeNotifying.SourceOf(null, true, -60), Is.Empty);
        }

        [Test]
        public void TheStatusLabelKeepsTheCountdownClearOfTheTime() {
            var target = new DateTime(2026, 9, 19, 19, 45, 0, DateTimeKind.Local);
            var dash = ConditionsReport.Separator;

            Assert.That(WaitForTimeNotifying.StatusLabel(target, "Nautical Dusk - 60m"),
                Is.EqualTo("Waiting until 19:45" + dash + "Nautical Dusk - 60m" + dash.TrimEnd() + " "));

            // Even with no source to name, the countdown needs separating: "Waiting until 19:45 01:23:45" reads as
            // two times.
            Assert.That(WaitForTimeNotifying.StatusLabel(target, string.Empty),
                Is.EqualTo("Waiting until 19:45" + dash.TrimEnd() + " "));

            // CoreUtil.Wait renders "{status} {countdown}", so the label's trailing space plus that one reproduce
            // the spacing used everywhere else.
            var rendered = WaitForTimeNotifying.StatusLabel(target, "Nautical Dusk - 60m") + " 01:23:45";
            Assert.That(rendered, Does.EndWith(dash + "01:23:45"));
            Assert.That(rendered, Does.Not.Contain("("), "no brackets left over");
        }

        [Test]
        public void TheAnnouncementSetsTheSourceApartFromTheTime() {
            var target = new DateTime(2026, 9, 19, 19, 45, 0, DateTimeKind.Local);

            Assert.That(WaitForTimeNotifying.Announcement(target, "Nautical Dusk - 60m"),
                Is.EqualTo("⏰ WAIT UNTIL **19:45**" + ConditionsReport.Separator + "__Nautical Dusk - 60m__"));
            Assert.That(WaitForTimeNotifying.Announcement(target, string.Empty),
                Is.EqualTo("⏰ WAIT UNTIL **19:45**"), "nothing trailing when there is no source");
        }

        [Test]
        public void TheResumeTimeIsAnnouncedWithTheOffsetAlreadyApplied() {
            var release = WaitForClearForecast.ReleaseTimeFor(RunStart, WaitUntil.ForecastClearTime, -20);
            Assert.That(WaitForClearForecast.WaitUntilBanner(release),
                Is.EqualTo("⏰ WAIT UNTIL **" + release.ToString("HH:mm") + "**"));
        }

        [Test]
        public void TheSignatureMovesOnlyWhenTheVerdictDoes() {
            var start = new DateTime(2026, 9, 18, 21, 0, 0, DateTimeKind.Utc);
            var waitingOne = new ClearRunResult(false, start, 2, new List<ForecastHour>(), "r");
            var waitingTwo = new ClearRunResult(false, start.AddMinutes(20), 2, new List<ForecastHour>(), "r");
            var clearNine = new ClearRunResult(true, start, 2, new List<ForecastHour>(), "r");
            var clearTen = new ClearRunResult(true, start.AddHours(1), 2, new List<ForecastHour>(), "r");

            // The clock advancing is not a forecast change: same verdict, same best run, no message.
            Assert.That(WaitForClearForecast.Signature(waitingTwo, 1), Is.EqualTo(WaitForClearForecast.Signature(waitingOne, 1)));
            // A longer run appearing, the gate opening, or the clear hours moving all are.
            Assert.That(WaitForClearForecast.Signature(waitingOne, 2), Is.Not.EqualTo(WaitForClearForecast.Signature(waitingOne, 1)));
            Assert.That(WaitForClearForecast.Signature(clearNine, 2), Is.Not.EqualTo(WaitForClearForecast.Signature(waitingOne, 2)));
            Assert.That(WaitForClearForecast.Signature(clearTen, 2), Is.Not.EqualTo(WaitForClearForecast.Signature(clearNine, 2)));
        }

        [Test]
        public void TheStatusNamesTheHoldTimeOnlyWhenThereIsOne() {
            var hold = new DateTime(2026, 9, 18, 22, 30, 0, DateTimeKind.Local);
            Assert.That(WaitForClearForecast.StatusFor(hold), Is.EqualTo(WaitForClearForecast.WaitBanner + " (22:30)"));
            Assert.That(WaitForClearForecast.StatusFor(null), Is.EqualTo(WaitForClearForecast.WaitBanner));
        }

        [Test]
        public void AKnownReleaseTimeIsNeverPolledStraightPast() {
            var now = new DateTime(2026, 9, 18, 21, 56, 55, DateTimeKind.Utc);

            // Nothing to hold for: the ordinary poll interval applies.
            Assert.That(WaitForClearForecast.NextCheck(now, null), Is.EqualTo(now + WaitForClearForecast.PollInterval));

            // A release inside the poll interval moves the check to exactly that time, instead of waking up
            // afterwards and leaving the sequence held past it.
            var release = now.AddMinutes(3);
            Assert.That(WaitForClearForecast.NextCheck(now, release), Is.EqualTo(release));

            // A release further out does not stretch the interval - the forecast is still re-read on schedule.
            Assert.That(WaitForClearForecast.NextCheck(now, now.AddHours(2)), Is.EqualTo(now + WaitForClearForecast.PollInterval));

            // A release already behind us ends the wait on the spot.
            Assert.That(WaitForClearForecast.NextCheck(now, now.AddMinutes(-1)), Is.LessThan(now));
        }

        [Test]
        public void ReportsRepeatOnTheConfiguredIntervalNotThePollInterval() {
            var sent = new DateTime(2026, 9, 18, 21, 0, 0, DateTimeKind.Utc);
            // A minute apart must mean a minute, even though the forecast is only re-read every five.
            Assert.That(WaitForClearForecast.DueForReport(sent, sent.AddSeconds(59), 60), Is.False);
            Assert.That(WaitForClearForecast.DueForReport(sent, sent.AddSeconds(60), 60), Is.True);
            Assert.That(WaitForClearForecast.DueForReport(sent, sent.AddMinutes(14), 900), Is.False);
            Assert.That(WaitForClearForecast.DueForReport(sent, sent.AddMinutes(15), 900), Is.True);
        }

        [Test]
        public void AnAbsurdlyShortIntervalIsHeldToTheFloor() {
            var sent = new DateTime(2026, 9, 18, 21, 0, 0, DateTimeKind.Utc);
            Assert.That(WaitForClearForecast.DueForReport(sent, sent.AddSeconds(5), 1), Is.False);
            Assert.That(WaitForClearForecast.DueForReport(sent, sent.AddSeconds(WaitForClearForecast.MinimumNotifyIntervalSeconds), 1), Is.True);
        }

        [Test]
        public void EveryWaitModeIsOfferedWithALabelAndATooltip() {
            // The combo box binds by value, so a mode missing from the list would simply never be selectable.
            foreach (WaitUntil mode in Enum.GetValues(typeof(WaitUntil))) {
                var option = WaitForClearForecast.WaitModes.SingleOrDefault(o => o.Value == mode);
                Assert.That(option, Is.Not.Null, $"{mode} has no entry");
                Assert.That(option.Label, Is.Not.Empty);
                Assert.That(option.Description, Is.Not.Empty);
            }
        }

        [Test]
        public void TheWaitAnnouncesItselfWithTheAgreedWording() {
            Assert.That(WaitForClearForecast.WaitBanner, Is.EqualTo("⏰ WAIT UNTIL CLEAR FORECAST"));
        }
    }

    [TestFixture]
    public class CloudMetricChoiceTests {
        private static readonly DateTime Base = new DateTime(2026, 9, 18, 20, 0, 0, DateTimeKind.Utc);

        private static ForecastHour Hour() => new ForecastHour(Base, 47, 0, 10, 20, 90);

        [TestCase(CloudCoverMetric.ModelTotal, 47d)]
        [TestCase(CloudCoverMetric.LowOnly, 10d)]
        [TestCase(CloudCoverMetric.MidOnly, 20d)]
        [TestCase(CloudCoverMetric.HighOnly, 90d)]
        public void EachLayerCanBeChosenOnItsOwn(CloudCoverMetric metric, double expected) {
            Assert.That(ForecastEvaluator.EffectiveCloud(Hour(), metric), Is.EqualTo(expected));
        }

        [Test]
        public void CombinedStillOverlapsAllThree() {
            // 10%, 20% and 90% at random overlap leaves 6.5% of the sky clear.
            Assert.That(ForecastEvaluator.EffectiveCloud(Hour(), CloudCoverMetric.CombinedLayers), Is.EqualTo(92.8).Within(0.05));
            Assert.That(ForecastEvaluator.EffectiveCloud(Hour(), CloudCoverMetric.LowAndMid), Is.EqualTo(28).Within(0.05));
        }

        [Test]
        public void ASingleLayerFallsBackToTheTotalWhenTheModelServesNoLayers() {
            var noLayers = new ForecastHour(Base, 42, 0);
            Assert.That(ForecastEvaluator.EffectiveCloud(noLayers, CloudCoverMetric.HighOnly), Is.EqualTo(42));
        }

        // Cirrus counts for half: low and mid cloud shut the sky, high cloud only veils it.
        [Test]
        public void HalfOfTheHighLayerCountsTowardsTheCloud() {
            var cirrus = new ForecastHour(Base, 100, 0, 0, 0, 100);
            Assert.That(ForecastEvaluator.EffectiveCloud(cirrus, CloudCoverMetric.LowMidHalfHigh), Is.EqualTo(50));
            Assert.That(ForecastEvaluator.EffectiveCloud(cirrus, CloudCoverMetric.LowAndMid), Is.EqualTo(0), "for comparison");
            Assert.That(ForecastEvaluator.EffectiveCloud(cirrus, CloudCoverMetric.ModelTotal), Is.EqualTo(100), "and the other way");

            // Low cloud still counts in full, and the layers still combine as overlapping fractions.
            Assert.That(ForecastEvaluator.EffectiveCloud(new ForecastHour(Base, 100, 0, 100, 0, 0), CloudCoverMetric.LowMidHalfHigh), Is.EqualTo(100));
            Assert.That(ForecastEvaluator.EffectiveCloud(new ForecastHour(Base, 0, 0, 50, 0, 100), CloudCoverMetric.LowMidHalfHigh), Is.EqualTo(75));

            // A model serving no layers at all falls back to its own total.
            Assert.That(ForecastEvaluator.EffectiveCloud(new ForecastHour(Base, 42, 0), CloudCoverMetric.LowMidHalfHigh), Is.EqualTo(42));
        }

        // Meteo-France AROME HD serves the layers and no total of its own.
        [Test]
        public void TheTotalFallsBackToTheLayersWhenAModelServesNoTotal() {
            var layersOnly = new ForecastHour(Base, null, 0, 0, 0, 50);
            Assert.That(ForecastEvaluator.EffectiveCloud(layersOnly, CloudCoverMetric.ModelTotal), Is.EqualTo(50));

            var nothing = new ForecastHour(Base, null, 0);
            Assert.That(ForecastEvaluator.EffectiveCloud(nothing, CloudCoverMetric.ModelTotal), Is.Null);
        }
    }

    [TestFixture]
    public class ForecastModelListTests {

        // Checked against what the API actually served on 2026-09-24: a model wrongly marked as serving precipitation
        // probability is judged on a value that is always null, which fails closed and never reads clear.
        [Test]
        public void EveryModelIsListedOnceWithAnId() {
            var all = ForecastModels.All;
            Assert.That(all.Select(m => m.Id), Is.Unique);
            Assert.That(all.Select(m => m.DisplayName), Is.Unique);
            Assert.That(all.All(m => !string.IsNullOrWhiteSpace(m.Id)), Is.True);
        }

        [Test]
        public void ModelsWithoutPrecipitationProbabilitySayCloudOnly() {
            foreach (var model in ForecastModels.All.Where(m => !m.SupportsPrecipitationProbability && m.Id != ForecastModel.AutoId)) {
                Assert.That(model.DisplayName, Does.Contain("only"), $"{model.Id} serves no precipitation probability and should say so");
            }
        }
    }

    // One list, shared by Wait Until Clear Forecast and Notify Forecast.
    [TestFixture]
    public class ForecastWindowChoiceTests {

        [Test]
        public void TheNightThenFixedSteps() {
            Assert.That(WaitForClearForecast.Windows.Select(w => w.ToString()), Is.EqualTo(new[] {
                "For the night", "Next 3 hours", "Next 6 hours", "Next 9 hours", "Next 12 hours", "Next 18 hours", "Next 24 hours"
            }));
        }

        [TestCase(0, 0)]
        [TestCase(-1, 0)]
        [TestCase(1, 3)]
        [TestCase(3, 3)]
        [TestCase(4, 6)]
        [TestCase(13, 18)]
        [TestCase(24, 24)]
        [TestCase(30, 24)]
        public void ASavedValueNoLongerOfferedMovesUpToTheNextOne(int saved, int expected) {
            Assert.That(WaitForClearForecast.SnapWindowHours(saved), Is.EqualTo(expected));
        }
    }
}
