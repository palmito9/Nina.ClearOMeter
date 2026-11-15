using NINA.Plugin.ClearOMeter.Forecast;
using NINA.Plugin.ClearOMeter.Settings;
using NINA.Plugin.ClearOMeter.Sky;
using NUnit.Framework;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace ClearOMeter.Tests {

    // A reading of -15 degC is clear in July and overcast in January, so the scatter of readings against cloud
    // cover is about 30 degC thick and no threshold drawn across it can hold all year. Almost none of that
    // thickness is the sensor: on consecutive clear hours it repeats to 0.7 degC. It is the baseline moving -
    // with the moisture in the air, with the sun on the housing, and with the sensor's own state over three
    // years - and a reading only means something once that is taken off it.
    //
    // So the calibration learns what a CLEAR sky reads in the conditions of the moment, and a reading is judged
    // by how far above that it sits. Three years of recorded hours, replayed in order with each day judged by a
    // baseline fitted only on the days before it.
    //
    // The fixture is one station, coordinates rounded, and it is a floor rather than a specification: part of
    // the disagreement left in it is Open-Meteo calling a fogged-in January night clear, which was confirmed
    // against the all-sky camera and which no mapping can repair.
    [TestFixture]
    public class ExcessMappingTests {
        private static readonly string FixturePath = Path.Combine(TestContext.CurrentContext.TestDirectory, "Data", "recorded-years.csv");

        private const double AnchorClear = 10d;
        private const double AnchorOvercast = 90d;

        private static IReadOnlyList<SkyHistoryRecord> Recorded() {
            var rows = File.ReadAllLines(FixturePath).Skip(1)
                .Select(SkyHistoryStore.ParseLine)
                .Where(r => r != null)
                .Select(r => r.WithMetric(CloudCoverMetric.LowMidHalfHigh))
                .Where(r => r.ModelCloudCover.HasValue && !double.IsNaN(r.Sky))
                .OrderBy(r => r.HourStartUtc)
                .ToList();
            Assert.That(rows.Count, Is.GreaterThan(15000), $"not enough recorded hours at {FixturePath}");
            return rows;
        }

        // Replay the record a day at a time. Each day is judged by a calibration fitted only on what came
        // before it, which is what the plugin has when it runs.
        private static List<(SkyHistoryRecord Record, double Excess, double Percent)> Replay(
                IReadOnlyList<SkyHistoryRecord> rows, bool perSunBand = true, bool followAir = true) {
            var output = new List<(SkyHistoryRecord, double, double)>();
            var days = rows.Select(r => r.HourStartUtc.Date).Distinct().OrderBy(d => d).ToList();
            var start = 0;
            foreach (var day in days) {
                while (start < rows.Count && rows[start].HourStartUtc < day.AddDays(-90)) {
                    start++;
                }
                var train = new List<SkyHistoryRecord>();
                for (var i = start; i < rows.Count && rows[i].HourStartUtc < day; i++) {
                    train.Add(rows[i]);
                }
                if (train.Count < 40) {
                    continue;
                }
                var fit = SkyCalibration.Fit(train, AnchorClear, AnchorOvercast, perSunBand, followAir);
                if (!fit.IsValid) {
                    continue;
                }
                foreach (var r in rows.Where(r => r.HourStartUtc.Date == day)) {
                    var context = SkyContext.From(r);
                    var excess = fit.Excess(r.Sky, context);
                    if (!double.IsNaN(excess)) {
                        output.Add((r, excess, fit.ToPercent(r.Sky, context)));
                    }
                }
            }
            Assert.That(output.Count, Is.GreaterThan(10000), "the replay produced almost nothing");
            return output;
        }

        private static double Pct(IEnumerable<double> values, double p) {
            var v = values.OrderBy(x => x).ToList();
            return v.Count == 0 ? double.NaN : v[Math.Min(v.Count - 1, (int)(v.Count * p))];
        }

        private static double Iqr(IEnumerable<double> values) {
            var v = values.ToList();
            return Pct(v, 0.75) - Pct(v, 0.25);
        }

        private static List<(SkyHistoryRecord Record, double Excess, double Percent)> replayed;

        private static List<(SkyHistoryRecord Record, double Excess, double Percent)> Once() {
            return replayed ??= Replay(Recorded());
        }

        private static bool IsClear(SkyHistoryRecord r) => r.ModelCloudCover.Value <= AnchorClear;

        private static bool IsOvercast(SkyHistoryRecord r) => r.ModelCloudCover.Value >= AnchorOvercast;

        private static readonly (string Name, Func<SkyHistoryRecord, bool> Keep)[] Slices = {
            ("winter", r => r.HourStartUtc.Month is 12 or 1 or 2),
            ("spring", r => r.HourStartUtc.Month is 3 or 4 or 5),
            ("summer", r => r.HourStartUtc.Month is 6 or 7 or 8),
            ("autumn", r => r.HourStartUtc.Month is 9 or 10 or 11),
            ("night", r => SkyCalibration.BandFor(r.SunAltitude) == SunBand.Night),
            ("full daylight", r => SkyCalibration.BandFor(r.SunAltitude) == SunBand.HighSun)
        };

        // The point of the whole exercise: a clear sky should read the same, in the new units, whatever the
        // season, whatever the sun is doing, and whichever state the sensor was in that year.
        [Test]
        public void AClearSkyReadsTheSameAllYear() {
            var clear = Once().Where(x => IsClear(x.Record)).ToList();
            var raw = clear.Select(x => x.Record.Sky).ToList();
            var excess = clear.Select(x => x.Excess).ToList();
            TestContext.Out.WriteLine($"{clear.Count} clear-labelled hours");
            TestContext.Out.WriteLine($"   as a temperature: median {Pct(raw, 0.5):0.0}, IQR {Iqr(raw):0.0}");
            TestContext.Out.WriteLine($"   as an excess:     median {Pct(excess, 0.5):0.0}, IQR {Iqr(excess):0.0}");

            Assert.That(Iqr(excess), Is.LessThan(Iqr(raw) / 2d), "the excess should be far tighter than the reading");
            Assert.That(Iqr(excess), Is.LessThan(3.5d), "a clear sky should sit within a few degrees of its baseline");

            foreach (var (name, keep) in Slices) {
                var v = clear.Where(x => keep(x.Record)).Select(x => x.Excess).ToList();
                if (v.Count < 100) {
                    continue;
                }
                TestContext.Out.WriteLine($"   {name,-14} median {Pct(v, 0.5),5:0.0}   IQR {Iqr(v),4:0.0}   ({v.Count} hours)");
                Assert.That(Math.Abs(Pct(v, 0.5)), Is.LessThan(2d), $"a clear {name} hour should still read near zero");
            }
        }

        private static (double Balanced, double Clear, double Overcast, int Hours) Judge(
                IEnumerable<(SkyHistoryRecord Record, double Excess, double Percent)> hours, Func<double, bool> saysClear) {
            int cr = 0, cn = 0, orr = 0, on = 0;
            foreach (var x in hours) {
                if (IsClear(x.Record)) {
                    cn++;
                    if (saysClear(x.Percent)) {
                        cr++;
                    }
                } else if (IsOvercast(x.Record)) {
                    on++;
                    if (!saysClear(x.Percent)) {
                        orr++;
                    }
                }
            }
            if (cn < 20 || on < 20) {
                return (double.NaN, double.NaN, double.NaN, 0);
            }
            var c = 100d * cr / cn;
            var o = 100d * orr / on;
            return ((c + o) / 2d, c, o, cn + on);
        }

        // One rule, applied everywhere, with nothing tuned per season.
        [Test]
        public void OneRuleHoldsInEverySeasonAndAtEverySunAltitude() {
            var all = Once();
            Func<double, bool> rule = percent => percent <= 50d;

            var overall = Judge(all, rule);
            TestContext.Out.WriteLine($"overall {overall.Balanced:0.0}% balanced "
                + $"(clear {overall.Clear:0.0}, overcast {overall.Overcast:0.0}, {overall.Hours} hours)");
            Assert.That(overall.Balanced, Is.GreaterThan(88d), "the whole record should classify well above the old 84%");

            foreach (var (name, keep) in Slices) {
                var s = Judge(all.Where(x => keep(x.Record)), rule);
                if (s.Hours == 0) {
                    continue;
                }
                TestContext.Out.WriteLine($"   {name,-14} {s.Balanced,5:0.0}%   clear {s.Clear,5:0.0}   overcast {s.Overcast,5:0.0}   ({s.Hours} hours)");
                Assert.That(s.Balanced, Is.GreaterThan(84d), $"{name} should hold up without being tuned for");
            }
        }

        // The half a gate acts on. Judging by the reading alone - one threshold in degrees across three years -
        // is what the plugin did before there was a baseline to subtract.
        [Test]
        public void ItBeatsJudgingTheReadingAlone() {
            var all = Once();
            var mine = Judge(all, p => p <= 50d);

            var best = (Balanced: 0d, Clear: 0d, Overcast: 0d, Cut: 0d);
            for (var cut = -30d; cut <= 5d; cut += 0.5d) {
                int cr = 0, cn = 0, orr = 0, on = 0;
                foreach (var x in all) {
                    if (IsClear(x.Record)) {
                        cn++;
                        if (x.Record.Sky <= cut) {
                            cr++;
                        }
                    } else if (IsOvercast(x.Record)) {
                        on++;
                        if (x.Record.Sky > cut) {
                            orr++;
                        }
                    }
                }
                var b = 50d * ((double)cr / cn + (double)orr / on);
                if (b > best.Balanced) {
                    best = (b, 100d * cr / cn, 100d * orr / on, cut);
                }
            }
            TestContext.Out.WriteLine($"best single threshold on the reading: {best.Cut:+0.0;-0.0} degC -> {best.Balanced:0.0}%");
            TestContext.Out.WriteLine($"the excess mapping:                            -> {mine.Balanced:0.0}%");

            Assert.That(mine.Balanced, Is.GreaterThan(best.Balanced + 4d),
                "subtracting the baseline should be worth several points over any fixed threshold in degrees");
            Assert.That(mine.Overcast, Is.GreaterThan(best.Overcast - 1d),
                "and it must not buy that with missed overcast hours");
        }

        // The half a gate acts on. Balanced accuracy can be lifted by calling everything clear, which is exactly
        // the wrong trade for something that decides whether to open a roof, so the overcast half carries its own
        // floor in every season and at every sun altitude.
        [Test]
        public void TheOvercastHalfIsNeverTradedAway() {
            var all = Once();
            var overall = Judge(all, p => p <= 50d);
            TestContext.Out.WriteLine($"overall overcast recall {overall.Overcast:0.0}%");
            Assert.That(overall.Overcast, Is.GreaterThan(82d), "most overcast hours must be caught");

            foreach (var (name, keep) in Slices) {
                var s = Judge(all.Where(x => keep(x.Record)), p => p <= 50d);
                if (s.Hours == 0) {
                    continue;
                }
                TestContext.Out.WriteLine($"   {name,-14} overcast {s.Overcast,5:0.0}%");
                Assert.That(s.Overcast, Is.GreaterThan(80d), $"{name} must not miss overcast hours");
            }
        }

        [Test]
        public void ABaselineFollowsBothTheMoistureAndTheAir() {
            var fit = new BaselineFit(-20d, 0.6d, 0.1d, -14d);
            Assert.That(fit.Baseline(10d, 20d), Is.EqualTo(-20d + 6d + 2d).Within(1e-9));
            Assert.That(fit.Baseline(double.NaN, 20d), Is.EqualTo(-14d), "no dew point, fall back to the plain level");
            Assert.That(fit.Baseline(10d, double.NaN), Is.EqualTo(-14d), "no air temperature either");
            Assert.That(fit.Baseline(), Is.EqualTo(-14d));

            var flat = new BaselineFit(-14d);
            Assert.That(flat.Baseline(10d, 20d), Is.EqualTo(-14d), "a flat baseline ignores both");
        }

        [Test]
        public void AReadingWithNoContextStillMaps() {
            var fit = SkyCalibration.Fit(Recorded(), AnchorClear, AnchorOvercast);
            Assert.That(fit.IsValid);

            var bare = fit.ToPercent(-14d);
            Assert.That(bare, Is.Not.NaN, "a reading without context must still map");
            Assert.That(bare, Is.EqualTo(fit.ToPercent(-14d, SkyContext.Unknown)).Within(1e-9));
            Assert.That(bare, Is.InRange(0d, 100d));
            Assert.That(fit.Excess(-14d, SkyContext.Unknown), Is.Not.NaN);
        }
    
        // The height of a point on the settings scatter is the reading, uncalibrated. Changing the cloud metric
        // changes which hours count as clear, where each point sits left to right and what colour it is. It must
        // not change the height: that is a measurement, and a measurement does not depend on a combo box.
        [Test]
        public void TheScatterPlotsTheReadingItselfWhateverMetricIsShown() {
            var raw = File.ReadAllLines(FixturePath).Skip(1).Select(SkyHistoryStore.ParseLine)
                .Where(r => r != null && !double.IsNaN(r.Sky)).ToList();
            var calibration = SkyCalibration.Fit(
                raw.Select(r => r.WithMetric(CloudCoverMetric.LowMidHalfHigh)).ToList(), AnchorClear, AnchorOvercast);
            Assert.That(calibration.IsValid, Is.True);

            List<double> reference = null;
            foreach (var metric in Enum.GetValues<CloudCoverMetric>()) {
                var model = CalibrationChart.Build(raw, metric, AnchorClear, AnchorOvercast, calibration, new ForecastChartColors());
                var heights = model.Series.OfType<OxyPlot.Series.ScatterSeries>()
                    .SelectMany(s => s.Points).Select(p => p.Y).OrderBy(y => y).ToList();
                TestContext.Out.WriteLine($"{metric,-16} {heights.Count} points, median {Pct(heights, 0.5):0.0} degC");

                Assert.That(heights.Count, Is.GreaterThan(10000), $"{metric} plotted almost nothing");
                if (reference == null) {
                    reference = heights;
                    continue;
                }
                Assert.That(heights.Count, Is.EqualTo(reference.Count), $"{metric} plotted a different set of hours");
                for (var i = 0; i < heights.Count; i++) {
                    Assert.That(heights[i], Is.EqualTo(reference[i]).Within(1e-9),
                        $"{metric} moved a point - the reading cannot depend on the metric");
                }
            }
        }

        // The second panel: the same hours as degrees above a clear sky. Its heights DO depend on the
        // calibration - that is the point of it - but they must not depend on which metric is displayed, which
        // is the mistake that was made on the raw panel and reverted.
        [Test]
        public void TheExcessPanelIsThinAndDoesNotMoveWithTheMetric() {
            var raw = File.ReadAllLines(FixturePath).Skip(1).Select(SkyHistoryStore.ParseLine)
                .Where(r => r != null && !double.IsNaN(r.Sky)).ToList();
            var calibration = SkyCalibration.Fit(
                raw.Select(r => r.WithMetric(CloudCoverMetric.LowMidHalfHigh)).ToList(), AnchorClear, AnchorOvercast);
            Assert.That(calibration.IsValid, Is.True);

            List<double> reference = null;
            foreach (var metric in Enum.GetValues<CloudCoverMetric>()) {
                var model = CalibrationChart.BuildExcess(raw, metric, AnchorClear, AnchorOvercast, calibration, new ForecastChartColors());
                var heights = model.Series.OfType<OxyPlot.Series.ScatterSeries>()
                    .SelectMany(s => s.Points).Select(p => p.Y).OrderBy(y => y).ToList();
                Assert.That(heights.Count, Is.GreaterThan(10000), $"{metric} plotted almost nothing");
                if (reference == null) {
                    reference = heights;
                } else {
                    Assert.That(heights.Count, Is.EqualTo(reference.Count), $"{metric} plotted a different set of hours");
                    for (var i = 0; i < heights.Count; i++) {
                        Assert.That(heights[i], Is.EqualTo(reference[i]).Within(1e-9),
                            $"{metric} moved a point on the excess panel");
                    }
                }
            }

            // and it has to be worth having: the clear hours should sit on zero, tightly
            var reference_model = CalibrationChart.BuildExcess(raw, CloudCoverMetric.LowMidHalfHigh,
                AnchorClear, AnchorOvercast, calibration, new ForecastChartColors());
            var clear = reference_model.Series.OfType<OxyPlot.Series.ScatterSeries>()
                .Single(s => (string)s.Tag == CalibrationChart.ClearAnchorsTag).Points.Select(p => p.Y).ToList();
            var rawClear = raw.Select(r => r.WithMetric(CloudCoverMetric.LowMidHalfHigh))
                .Where(r => r.ModelCloudCover.HasValue && r.ModelCloudCover.Value <= AnchorClear)
                .Select(r => r.Sky).ToList();
            TestContext.Out.WriteLine($"clear hours as a reading: median {Pct(rawClear, 0.5):0.0}, IQR {Iqr(rawClear):0.0}");
            TestContext.Out.WriteLine($"clear hours as an excess: median {Pct(clear, 0.5):0.0}, IQR {Iqr(clear):0.0}");

            Assert.That(Math.Abs(Pct(clear, 0.5)), Is.LessThan(1.5d), "a clear hour should sit on zero");
            Assert.That(Iqr(clear), Is.LessThan(3.5d), "and the clear band should be a few degrees, not thirty");
            Assert.That(Iqr(clear), Is.LessThan(Iqr(rawClear) / 2d), "much tighter than the raw panel");

            // the clear line is zero by construction; the overcast line follows the metric
            var lines = reference_model.Annotations.OfType<OxyPlot.Annotations.LineAnnotation>().ToList();
            Assert.That(lines.Single(a => (string)a.Tag == CalibrationChart.ClearBaselineTag).Y, Is.EqualTo(0).Within(1e-9));
            Assert.That(lines.Single(a => (string)a.Tag == CalibrationChart.OvercastBaselineTag).Y,
                Is.GreaterThan(SkyCalibration.MinSeparation));
        }
}
}
