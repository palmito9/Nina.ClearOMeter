using NINA.Plugin.ClearOMeter.Forecast;
using NINA.Plugin.ClearOMeter.Settings;
using NINA.Plugin.ClearOMeter.Sky;
using NUnit.Framework;
using OxyPlot;
using OxyPlot.Annotations;
using OxyPlot.Series;
using System;
using System.Collections.Generic;
using System.Linq;

namespace ClearOMeter.Tests {

    [TestFixture]
    public class CalibrationChartTests {
        private static readonly DateTime Base = new DateTime(2026, 9, 20, 18, 0, 0, DateTimeKind.Utc);

        private static IReadOnlyList<SkyHistoryRecord> Hours() {
            var rows = new List<SkyHistoryRecord>();
            for (var i = 0; i < 12; i++) {
                rows.Add(new SkyHistoryRecord { HourStartUtc = Base.AddHours(i), Sky = -20, Humidity = 50, CloudTotal = 0, LabelResolved = true });
                rows.Add(new SkyHistoryRecord { HourStartUtc = Base.AddDays(1).AddHours(i), Sky = -5, Humidity = 50, CloudTotal = 100, LabelResolved = true });
                rows.Add(new SkyHistoryRecord { HourStartUtc = Base.AddDays(2).AddHours(i), Sky = -12, Humidity = 50, CloudTotal = 50, LabelResolved = true });
            }
            return rows;
        }

        private static ScatterSeries Series(PlotModel model, string tag) {
            return model.Series.OfType<ScatterSeries>().Single(s => (string)s.Tag == tag);
        }

        private static PlotModel Build(SkyCalibrationResult calibration = null) {
            return CalibrationChart.Build(Hours(), CloudCoverMetric.ModelTotal, 10, 90, calibration, new ForecastChartColors());
        }

        [Test]
        public void EachHourIsAPointAndTheAnchorsAreToldApart() {
            var model = Build();

            Assert.That(Series(model, CalibrationChart.ClearAnchorsTag).Points, Has.Count.EqualTo(12));
            Assert.That(Series(model, CalibrationChart.OvercastAnchorsTag).Points, Has.Count.EqualTo(12));
            Assert.That(Series(model, CalibrationChart.MiddlingTag).Points, Has.Count.EqualTo(12), "drawn, but no part of the fit");

            var clear = Series(model, CalibrationChart.ClearAnchorsTag).Points[0];
            Assert.That(clear.X, Is.EqualTo(0), "the model's cloud cover across");
            Assert.That(clear.Y, Is.EqualTo(-20), "what the sensor read, up");
            Assert.That(Series(model, CalibrationChart.ClearAnchorsTag).MarkerFill, Is.EqualTo(CalibrationChart.ClearPoint));
            Assert.That(Series(model, CalibrationChart.OvercastAnchorsTag).MarkerFill, Is.EqualTo(CalibrationChart.OvercastPoint));
        }

        // The hours are plotted on whichever cloud number the calibration is anchored on, or the picture would not
        // match the fit it is there to explain.
        [Test]
        public void ThePointsFollowTheConfiguredMetric() {
            var cirrus = new[] {
                new SkyHistoryRecord { HourStartUtc = Base, Sky = -14, CloudTotal = 100, CloudLow = 0, CloudMid = 0, CloudHigh = 100, LabelResolved = true }
            };

            var onTotal = CalibrationChart.Build(cirrus, CloudCoverMetric.ModelTotal, 10, 90, null, new ForecastChartColors());
            var onLayers = CalibrationChart.Build(cirrus, CloudCoverMetric.LowAndMid, 10, 90, null, new ForecastChartColors());

            Assert.That(Series(onTotal, CalibrationChart.OvercastAnchorsTag).Points.Single().X, Is.EqualTo(100));
            Assert.That(Series(onLayers, CalibrationChart.ClearAnchorsTag).Points.Single().X, Is.EqualTo(0));
        }

        [Test]
        public void TheFittedBaselinesAreDrawnAcrossThePoints() {
            var calibration = new SkyCalibrationResult {
                IsValid = true, ClearIntercept = -20, OvercastIntercept = -6
            };
            var model = Build(calibration);

            var lines = model.Annotations.OfType<LineAnnotation>().ToList();
            Assert.That(lines.Single(a => (string)a.Tag == CalibrationChart.ClearBaselineTag).Y, Is.EqualTo(-20).Within(1e-9));
            Assert.That(lines.Single(a => (string)a.Tag == CalibrationChart.OvercastBaselineTag).Y, Is.EqualTo(-6).Within(1e-9));
        }

        // Dots while they can be told apart, open marks once they cannot.
        [TestCase(1, MarkerType.Circle)]
        [TestCase(400, MarkerType.Circle)]
        [TestCase(401, MarkerType.Plus)]
        [TestCase(3000, MarkerType.Plus)]
        [TestCase(3001, MarkerType.Cross)]
        [TestCase(18000, MarkerType.Cross)]
        public void TheMarkerFollowsHowManyHoursThereAre(int points, MarkerType expected) {
            Assert.That(CalibrationChart.MarkerFor(points).Type, Is.EqualTo(expected));
        }

        [Test]
        public void ACrowdedChartIsDrawnInOpenMarks() {
            var many = Enumerable.Range(0, 5000).Select(i => new SkyHistoryRecord {
                HourStartUtc = Base.AddHours(i), Sky = -20 + (i % 15), Humidity = 50, CloudTotal = i % 101, LabelResolved = true
            }).ToList();

            var model = CalibrationChart.Build(many, CloudCoverMetric.ModelTotal, 10, 90, null, new ForecastChartColors());
            var series = Series(model, CalibrationChart.ClearAnchorsTag);

            Assert.That(series.MarkerType, Is.EqualTo(MarkerType.Cross));
            Assert.That(series.MarkerFill, Is.EqualTo(OxyColors.Transparent), "an open mark, not a blob");
            Assert.That(series.MarkerStroke.R, Is.EqualTo(CalibrationChart.ClearPoint.R), "and it keeps its class colour");
            Assert.That(series.MarkerStroke.A, Is.LessThan((byte)255), "let through, so density shows");
            Assert.That(series.MarkerStrokeThickness, Is.GreaterThan(0));
        }

        [Test]
        public void AQuietChartKeepsItsDots() {
            var series = Series(Build(), CalibrationChart.ClearAnchorsTag);
            Assert.That(series.MarkerType, Is.EqualTo(MarkerType.Circle));
            Assert.That(series.MarkerFill, Is.EqualTo(CalibrationChart.ClearPoint));
        }

        [Test]
        public void WithoutACalibrationThereAreNoBaselinesToDraw() {
            Assert.That(Build().Annotations.OfType<LineAnnotation>(), Is.Empty);
            Assert.That(Build(new SkyCalibrationResult { IsValid = false }).Annotations.OfType<LineAnnotation>(), Is.Empty);
        }

        [Test]
        public void AnEmptyHistoryStillDraws() {
            var model = CalibrationChart.Build(Array.Empty<SkyHistoryRecord>(), CloudCoverMetric.ModelTotal, 10, 90, null, new ForecastChartColors());
            Assert.That(model.Series.OfType<ScatterSeries>().All(s => s.Points.Count == 0), Is.True);
            Assert.That(new SvgExporter { Width = 300, Height = 220 }.ExportToString(model), Does.Contain("svg"));
        }
    
        // Uncalibrated or calibrated, the points are the readings. Only the two lines follow the fit.
        [Test]
        public void ThePointsAreTheReadingsCalibratedOrNot() {
            var withFit = Build(new SkyCalibrationResult { IsValid = true, ClearIntercept = -20, OvercastIntercept = -6 });
            var without = Build();

            var a = Series(withFit, CalibrationChart.ClearAnchorsTag).Points.Select(p => p.Y).OrderBy(y => y).ToList();
            var b = Series(without, CalibrationChart.ClearAnchorsTag).Points.Select(p => p.Y).OrderBy(y => y).ToList();
            Assert.That(a, Is.EqualTo(b), "a calibration must not move the points");
            Assert.That(a.All(y => y <= -5d), "and they are raw sky temperatures");
        }
}
}
