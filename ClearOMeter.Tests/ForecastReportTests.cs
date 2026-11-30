using NINA.Plugin.ClearOMeter.Forecast;
using NINA.Plugin.ClearOMeter.Notifications;
using NINA.Plugin.ClearOMeter.Settings;
using NUnit.Framework;
using System;
using System.Collections.Generic;
using System.Linq;

namespace ClearOMeter.Tests {

    [TestFixture]
    public class ForecastReportTests {
        private static readonly DateTime Base = new DateTime(2026, 9, 18, 18, 0, 0, DateTimeKind.Utc);

        private const char NewLine = (char)10;

        private static readonly ForecastThresholds Thresholds =
            new ForecastThresholds(20, 20, 80, true, CloudCoverMetric.ModelTotal);

        private static ForecastSnapshot Snapshot(params double[] cloud) {
            var hours = new List<ForecastHour>();
            for (var i = 0; i < cloud.Length; i++) {
                hours.Add(new ForecastHour(Base.AddHours(i), cloud[i], 0));
            }
            return ForecastSnapshot.Success(Base, "meteoswiss_icon_ch1", 46.5, 6.6, hours);
        }

        private static (DateTime from, DateTime to) Window(int hours) {
            var from = Base.ToLocalTime();
            return (from, from.AddHours(hours));
        }

        [Test]
        public void TheStripDrawsOneBarPerHourAndRisesWithCloudCover() {
            var snapshot = Snapshot(0, 20, 50, 100);
            var bars = ForecastReport.Bars(ForecastReport.Within(snapshot, Window(4).from, Window(4).to), Thresholds, 1);

            Assert.That(bars, Has.Length.EqualTo(4));
            Assert.That(bars[0], Is.EqualTo('▁'));
            Assert.That(bars[3], Is.EqualTo('█'));
            // Strictly rising input must never produce a falling bar.
            Assert.That(bars.Zip(bars.Skip(1), (a, b) => b >= a), Is.All.True);
        }

        [Test]
        public void AnHourWithNoNumberLeavesAGapRatherThanReadingAsClear() {
            var snapshot = ForecastSnapshot.Success(Base, "m", 0, 0, new List<ForecastHour> {
                new ForecastHour(Base, null, 0)
            });
            Assert.That(ForecastReport.Bars(snapshot.Hours, Thresholds, 1), Is.EqualTo("·"));
        }

        [Test]
        public void TheRulerPutsEachClockTimeOverItsOwnBar() {
            var snapshot = Snapshot(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);
            var hours = ForecastReport.Within(snapshot, Window(12).from, Window(12).to);
            var perHour = ForecastReport.BarsPerHour(hours.Count);
            var ruler = ForecastReport.Ruler(hours, perHour);
            var bars = ForecastReport.Bars(hours, Thresholds, perHour);

            // Only the last label may run past the end of the strip, and only by its own width.
            Assert.That(ruler.Length, Is.LessThanOrEqualTo(ForecastReport.LeadPad + bars.Length + ForecastReport.LabelWidth));

            var every = ForecastReport.RulerEveryHours(perHour);
            var labelled = 0;
            for (var i = 0; i < hours.Count; i++) {
                var local = hours[i].StartUtc.ToLocalTime();
                if (local.Hour % every != 0) {
                    continue;
                }
                // Every labelled hour gets its time, including the last one, positioned over its own bar.
                Assert.That(ruler.Substring(ForecastReport.LeadPad + (i * perHour), ForecastReport.LabelWidth),
                    Is.EqualTo(local.ToString("HH:mm")));
                labelled++;
            }
            Assert.That(labelled, Is.GreaterThanOrEqualTo(3), "a night carries several clock times");
        }

        [Test]
        public void NowIsMarkedOnTheRulerAtTheBarItFallsOn() {
            var snapshot = Snapshot(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);
            var hours = ForecastReport.Within(snapshot, Window(12).from, Window(12).to);
            var perHour = ForecastReport.BarsPerHour(hours.Count);

            // Forty minutes into the third hour lands on whichever bar covers that part of the hour - stated as a
            // fraction of the hour rather than a bar number, so the test says the same thing at any density.
            var now = Base.AddHours(2).AddMinutes(40);
            var index = ForecastReport.NowIndex(hours, now, perHour);
            Assert.That(index, Is.EqualTo(ForecastReport.LeadPad + (int)((2 + (40 / 60d)) * perHour)));
            Assert.That(index, Is.GreaterThanOrEqualTo(ForecastReport.LeadPad + (2 * perHour)), "inside the third hour");
            Assert.That(index, Is.LessThan(ForecastReport.LeadPad + (3 * perHour)), "and not yet into the fourth");
            Assert.That(ForecastReport.Ruler(hours, perHour, index), Does.Contain(ForecastReport.NowMark.ToString()));
        }

        [Test]
        public void AStripForANightNotYetBegunIsMarkedBeforeItsFirstBar() {
            var snapshot = Snapshot(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);
            var hours = ForecastReport.Within(snapshot, Window(12).from, Window(12).to);
            var perHour = ForecastReport.BarsPerHour(hours.Count);

            var index = ForecastReport.NowIndex(hours, Base.AddHours(-3), perHour);
            Assert.That(index, Is.Zero, "the lead cell, ahead of every bar");

            // The lead cell is kept clear of labels, so the mark is never pushed inwards and mistaken for a time
            // inside the night.
            var ruler = ForecastReport.Ruler(hours, perHour, index);
            Assert.That(ruler[0], Is.EqualTo(ForecastReport.NowMark));
        }

        [Test]
        public void AStripForANightAlreadySpentIsMarkedAfterItsLastBar() {
            var snapshot = Snapshot(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);
            var hours = ForecastReport.Within(snapshot, Window(12).from, Window(12).to);
            var perHour = ForecastReport.BarsPerHour(hours.Count);

            var index = ForecastReport.NowIndex(hours, Base.AddHours(99), perHour);
            Assert.That(index, Is.EqualTo(ForecastReport.LeadPad + (hours.Count * perHour)));

            var ruler = ForecastReport.Ruler(hours, perHour, index);
            Assert.That(ruler, Does.EndWith(ForecastReport.NowMark.ToString()), "past the end, and past the last time");
            Assert.That(ruler, Does.Contain("06:00"), "the last clock time survives it");
        }

        [Test]
        public void TheMarkStepsAsideRatherThanCostingAClockTime() {
            var snapshot = Snapshot(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);
            var hours = ForecastReport.Within(snapshot, Window(12).from, Window(12).to);
            var perHour = ForecastReport.BarsPerHour(hours.Count);
            var every = ForecastReport.RulerEveryHours(perHour);

            var labelled = Enumerable.Range(0, hours.Count)
                .First(i => hours[i].StartUtc.ToLocalTime().Hour % every == 0 && i > 0);
            var at = ForecastReport.LeadPad + (labelled * perHour);
            var label = hours[labelled].StartUtc.ToLocalTime().ToString("HH:mm");

            // Landing late in a clock time puts the mark after it; landing early puts it before. Either way the
            // time itself survives intact - a label is five of every nine cells, so collisions are the common case.
            var late = ForecastReport.Ruler(hours, perHour, at + 4);
            Assert.That(late.Substring(at, ForecastReport.LabelWidth), Is.EqualTo(label));
            Assert.That(late[at + ForecastReport.LabelWidth], Is.EqualTo(ForecastReport.NowMark));

            var early = ForecastReport.Ruler(hours, perHour, at);
            Assert.That(early.Substring(at, ForecastReport.LabelWidth), Is.EqualTo(label));
            Assert.That(early[at - 1], Is.EqualTo(ForecastReport.NowMark));
        }

        [Test]
        public void TheHourTheNightEndsOnIsStillLabelled() {
            // A window whose last hour is a labelled one: its label needs five characters against three bars, and
            // used to be dropped for not fitting - losing the end of the night, the time most worth reading.
            var snapshot = Snapshot(0, 0, 0, 0, 0, 0, 0);
            var hours = ForecastReport.Within(snapshot, Window(7).from, Window(7).to);
            var perHour = ForecastReport.BarsPerHour(hours.Count);
            var every = ForecastReport.RulerEveryHours(perHour);
            var ruler = ForecastReport.Ruler(hours, perHour);

            var last = hours[hours.Count - 1].StartUtc.ToLocalTime();
            if (last.Hour % every == 0) {
                Assert.That(ruler, Does.EndWith(last.ToString("HH:mm")));
            }
            Assert.That(ruler.TrimEnd(), Is.EqualTo(ruler), "no trailing space is left behind");
        }

        [Test]
        public void IntermediateBarsAreInterpolatedSoTheStripReadsAsACurve() {
            var snapshot = Snapshot(0, 100);
            var hours = ForecastReport.Within(snapshot, Window(2).from, Window(2).to);
            var values = ForecastReport.Smooth(hours, Thresholds, 4);

            // Four bars per hour: the hour's own value, then the steps towards the next hour.
            Assert.That(values, Has.Count.EqualTo(8));
            Assert.That(values[0], Is.EqualTo(0));
            Assert.That(values[1], Is.EqualTo(25));
            Assert.That(values[2], Is.EqualTo(50));
            Assert.That(values[3], Is.EqualTo(75));
            // The last hour has nothing to run towards, so it holds its value instead of falling off.
            Assert.That(values[4], Is.EqualTo(100));
            Assert.That(values[7], Is.EqualTo(100));

            var bars = ForecastReport.Bars(hours, Thresholds, 4);
            Assert.That(bars, Has.Length.EqualTo(8));
            Assert.That(bars[0], Is.EqualTo('▁'));
            Assert.That(bars[7], Is.EqualTo('█'));
        }

        [Test]
        public void AMissingHourStaysAGapInsteadOfBeingInterpolatedOver() {
            var hours = new List<ForecastHour> {
                new ForecastHour(Base, 0, 0),
                new ForecastHour(Base.AddHours(1), null, 0),
                new ForecastHour(Base.AddHours(2), 100, 0)
            };
            var values = ForecastReport.Smooth(hours, Thresholds, 2);

            Assert.That(values[0], Is.EqualTo(0), "the hour before the gap keeps its own value");
            Assert.That(values[1], Is.EqualTo(0), "and does not slide towards a number that is not there");
            Assert.That(values[2], Is.Null);
            Assert.That(values[3], Is.Null);
            Assert.That(values[4], Is.EqualTo(100));
        }

        [Test]
        public void TheStripNarrowsItsBarsRatherThanWrappingOnALongWindow() {
            Assert.That(ForecastReport.BarsPerHour(10), Is.EqualTo(3), "a night fits three bars an hour");
            Assert.That(ForecastReport.BarsPerHour(10) * 10, Is.LessThanOrEqualTo(ForecastReport.MaxBars));
            Assert.That(ForecastReport.BarsPerHour(24) * 24, Is.LessThanOrEqualTo(ForecastReport.MaxBars));
            Assert.That(ForecastReport.BarsPerHour(24), Is.LessThan(3), "a full day drops to fewer bars an hour");

            // Whatever the density, a label always has room to sit without touching its neighbour.
            foreach (var hours in new[] { 6, 10, 16, 24 }) {
                var perHour = ForecastReport.BarsPerHour(hours);
                Assert.That(ForecastReport.RulerEveryHours(perHour) * perHour, Is.GreaterThanOrEqualTo(6), $"{hours}h");
            }
        }

        [Test]
        public void TheHeadlineNamesTheModelAndTheLongestClearRun() {
            var snapshot = Snapshot(90, 5, 5, 5, 90);
            var window = Window(5);
            var message = ForecastReport.Format(snapshot, Thresholds, window.from, window.to, "MeteoSwiss ICON");

            Assert.That(message, Does.Contain("MeteoSwiss ICON"));
            Assert.That(message, Does.Contain("3h clear from " + Base.AddHours(1).ToLocalTime().ToString("HH:mm")));

            // Headline, the strip behind its cloud mark, the ruler.
            var lines = message.Split('\n');
            Assert.That(lines, Has.Length.EqualTo(3));
            Assert.That(lines[1], Does.StartWith("☁️ `"), "the cloud mark prefixes the strip itself");
            Assert.That(lines[2], Does.StartWith("🕐 `"), "and the ruler carries one too, so the two stay aligned");
        }

        [Test]
        public void AnOvercastNightSaysSoInsteadOfNamingARun() {
            var window = Window(3);
            var message = ForecastReport.Format(Snapshot(90, 95, 100), Thresholds, window.from, window.to, "m");
            Assert.That(message, Does.Contain("no clear hours"));
        }

        [Test]
        public void RainIsCalledOutOnlyWhenItPassesTheThreshold() {
            var quiet = ForecastSnapshot.Success(Base, "m", 0, 0, new List<ForecastHour> {
                new ForecastHour(Base, 5, 10)
            });
            var wet = ForecastSnapshot.Success(Base, "m", 0, 0, new List<ForecastHour> {
                new ForecastHour(Base, 5, 60)
            });
            var window = Window(1);

            Assert.That(ForecastReport.Format(quiet, Thresholds, window.from, window.to, "m"), Does.Not.Contain("💧"));
            Assert.That(ForecastReport.Format(wet, Thresholds, window.from, window.to, "m"), Does.Contain("60%"));
        }

        [Test]
        public void AFailedFetchSaysSoRatherThanDrawingAnEmptyStrip() {
            var failed = ForecastSnapshot.Failure(Base, "m", 0, 0, "host unreachable");
            var window = Window(4);

            Assert.That(ForecastReport.Format(failed, Thresholds, window.from, window.to, "m"), Does.Contain("host unreachable"));
            Assert.That(ForecastReport.Format(null, Thresholds, window.from, window.to, "m"), Does.Contain("no forecast yet"));
        }

        // A phone reflows a chat line past about forty characters, and a reflowed strip drops the clock times
        // onto the wrong bars - the one failure the whole monospace convention exists to prevent. So the cap
        // belongs to the rendered line, not to the bar count: the ruler is the longer of the two lines, because
        // the last label hangs off the end of the strip, and it is the one that has to fit.
        [Test]
        public void NeitherStripLineOutgrowsAPhoneForAnyLengthOfNight() {
            for (var length = 1; length <= ForecastReport.MaxHours; length++) {
                var snapshot = Snapshot(Enumerable.Repeat(10d, length).ToArray());
                var window = Window(length);
                var message = ForecastReport.Format(snapshot, Thresholds, window.from, window.to, "m");

                foreach (var line in message.Split(NewLine).Skip(1)) {
                    var cells = line.Substring(line.IndexOf('`') + 1).TrimEnd('`');
                    Assert.That(cells.Length, Is.LessThanOrEqualTo(ForecastReport.MaxWidth), $"{length}h: {cells}");
                }
            }
        }

        // The two lines are only readable together, so whatever the cap costs the bars, it must cost the ruler
        // the same: equal lead, one ruler cell per bar, and the overhang paid for out of the same budget.
        [Test]
        public void TheRulerIsBuiltToTheSameBudgetAsTheBars() {
            Assert.That(ForecastReport.MaxBars + ForecastReport.LeadPad + ForecastReport.LabelWidth,
                Is.EqualTo(ForecastReport.MaxWidth), "the bars get what is left once the lead and the overhang are paid");

            var snapshot = Snapshot(Enumerable.Repeat(10d, 16).ToArray());
            var hours = ForecastReport.Within(snapshot, Window(16).from, Window(16).to);
            var perHour = ForecastReport.BarsPerHour(hours.Count);

            Assert.That(ForecastReport.Bars(hours, Thresholds, perHour), Has.Length.LessThanOrEqualTo(ForecastReport.MaxBars));
            Assert.That(ForecastReport.Ruler(hours, perHour, ForecastReport.LeadPad + (hours.Count * perHour)),
                Has.Length.LessThanOrEqualTo(ForecastReport.MaxWidth), "mark past the last bar and all");
        }

        [Test]
        public void TheStripNeverGrowsPastOneLine() {
            var snapshot = Snapshot(Enumerable.Repeat(10d, 48).ToArray());
            var window = Window(48);
            var hours = ForecastReport.Within(snapshot, window.from, window.to);
            Assert.That(hours, Has.Count.EqualTo(ForecastReport.MaxHours));
        }
    }
}
