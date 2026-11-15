using NINA.Plugin.ClearOMeter.Settings;
using NINA.Plugin.ClearOMeter.DarkTime;
using NINA.Plugin.ClearOMeter.Forecast;
using NUnit.Framework;
using OxyPlot;
using OxyPlot.Annotations;
using OxyPlot.Axes;
using OxyPlot.Series;

namespace ClearOMeter.Tests {

    [TestFixture]
    public class ForecastChartTests {
        private static readonly DateTime Now = new DateTime(2026, 9, 17, 21, 30, 0, DateTimeKind.Local);
        private static readonly DateTime From = Now.AddHours(-6);
        private static readonly DateTime To = Now.AddHours(48);

        private static PlotModel Build(IReadOnlyList<DarkWindow> windows = null, ForecastSnapshot snapshot = null) {
            return ForecastChart.Build(snapshot, From, To, Now, windows ?? Array.Empty<DarkWindow>(), new ForecastChartColors());
        }

        // DateTimeAxis and DegreeAxis both derive from LinearAxis, so the percentage axis is the vertical one that is
        // not the degree scale.
        private static LinearAxis ValueAxis(PlotModel model) {
            return model.Axes.OfType<LinearAxis>().Single(a => a.IsVertical() && !(a is DegreeAxis));
        }

        private static LiveAxisSpec PercentAxis() {
            return new LiveAxisSpec {
                Minimum = 0,
                Maximum = ForecastChart.YMaximum,
                ClearTo = 20,
                OvercastFrom = 80,
                LabelFormat = "{0:0}%",
            };
        }

        private static LiveAxisSpec TemperatureAxis() {
            return new LiveAxisSpec {
                ClearTo = -5,
                OvercastFrom = 0,
                LabelFormat = "{0:0.0} C",
            };
        }

        private static ForecastSnapshot Snapshot() {
            var startUtc = From.ToUniversalTime();
            var hours = Enumerable.Range(0, 54)
                .Select(i => new ForecastHour(new DateTime(startUtc.Year, startUtc.Month, startUtc.Day, startUtc.Hour, 0, 0, DateTimeKind.Utc).AddHours(i), 10 + i, i))
                .ToList();
            return ForecastSnapshot.Success(DateTime.UtcNow, "meteoswiss_icon_seamless", 46.5, 6.6, hours);
        }

        [Test]
        public void TimeAxisIsPinnedToTheRequestedRange_SoThereAreNoSideGaps() {
            var model = Build();
            var hourAxis = model.Axes.OfType<DateTimeAxis>().First(a => a.Key == ForecastChart.HourAxisKey);
            Assert.That(hourAxis.Minimum, Is.EqualTo(DateTimeAxis.ToDouble(From)).Within(1e-9));
            Assert.That(hourAxis.Maximum, Is.EqualTo(DateTimeAxis.ToDouble(To)).Within(1e-9));
            Assert.That(hourAxis.MinimumPadding, Is.Zero);
            Assert.That(hourAxis.MaximumPadding, Is.Zero);
        }

        [Test]
        public void PlotHasNoOuterPadding() {
            var model = Build();
            Assert.That(model.Padding.Left, Is.Zero);
            Assert.That(model.Padding.Right, Is.Zero);
            Assert.That(model.PlotMargins.Right, Is.LessThanOrEqualTo(12));
            Assert.That(model.PlotMargins.Left, Is.GreaterThanOrEqualTo(40), "room for the 100% label");
            // The bottom is left automatic: it carries two tiers of labels now, and a fixed height sized for one
            // drew the day names below the control, where they were clipped away.
            Assert.That(double.IsNaN(model.PlotMargins.Bottom), Is.True, "the bottom sizes itself to the tiers it holds");
        }

        [Test]
        public void YAxisLeavesHeadroomAboveFullCloudCover_SoA100PercentLineIsNotClipped() {
            var model = Build();
            var y = ValueAxis(model);
            Assert.That(y.Maximum, Is.GreaterThan(100));
            Assert.That(y.LabelFormatter(100), Is.EqualTo("100%"));
            Assert.That(y.LabelFormatter(y.Maximum), Is.Empty);
        }

        [Test]
        public void HoursOnOneTier_DaysOnTheOneBelow() {
            var model = Build();
            var bottom = model.Axes.OfType<DateTimeAxis>().Where(a => a.Position == AxisPosition.Bottom).ToList();
            Assert.That(bottom, Has.Count.EqualTo(2), "hours, and days underneath them");

            var hours = bottom.Single(a => !(a is DayAxis));
            var days = bottom.OfType<DayAxis>().Single();
            Assert.That(hours.StringFormat, Is.EqualTo("HH"));
            Assert.That(days.PositionTier, Is.EqualTo(1), "below the hour labels, outside the plot");
            Assert.That(days.MajorGridlineStyle, Is.EqualTo(LineStyle.None), "no second grid over the data");

            // Nothing about the days is drawn inside the plot area any more.
            Assert.That(model.Annotations.OfType<TextAnnotation>().Any(), Is.False, "no in-plot day labels");
        }

        [Test]
        public void TonightIsSummarisedByTheStretchToComeAndTheWholeNight() {
            var dusk = new DateTime(2026, 9, 20, 20, 0, 0, DateTimeKind.Local);
            var stretches = new[] {
                (start: dusk, end: dusk.AddHours(1.5)),               // over by midnight
                (start: dusk.AddHours(4), end: dusk.AddHours(6.1)),   // the one worth planning around
                (start: dusk.AddHours(8), end: dusk.AddHours(9.7))
            };

            // Mid-way through the night the first stretch is history: the number to show is the next one.
            var (window, total) = ForecastChart.ClearHoursSummary(stretches, dusk.AddHours(3));
            Assert.That(window, Is.EqualTo(2.1).Within(1e-9));
            Assert.That(total, Is.EqualTo(5.3).Within(1e-9), "every clear hour of the night, spread or not");

            // Inside a stretch, that stretch is the one being planned around - not the one after it.
            Assert.That(ForecastChart.ClearHoursSummary(stretches, dusk.AddHours(5)).window, Is.EqualTo(2.1).Within(1e-9));

            // Before the night starts, the first stretch of it.
            Assert.That(ForecastChart.ClearHoursSummary(stretches, dusk.AddHours(-2)).window, Is.EqualTo(1.5).Within(1e-9));

            // After the last one, there is nothing left to plan around, but the night's total still stands.
            var spent = ForecastChart.ClearHoursSummary(stretches, dusk.AddHours(11));
            Assert.That(spent.window, Is.Zero);
            Assert.That(spent.total, Is.EqualTo(5.3).Within(1e-9));

            Assert.That(ForecastChart.ClearHoursSummary(Array.Empty<(DateTime, DateTime)>(), dusk), Is.EqualTo((0d, 0d)));
        }

        [Test]
        public void AChartShorterThanADayIsNotCaptioned() {
            var from = new DateTime(2026, 9, 20, 9, 0, 0, DateTimeKind.Local);
            var daytime = ForecastChart.Build(null, from, from.AddHours(8), from.AddHours(1), Array.Empty<DarkWindow>(), new ForecastChartColors());
            Assert.That(daytime.Axes.OfType<DayAxis>(), Is.Empty, "a few hours of one day");
            Assert.That(daytime.Axes.OfType<DateTimeAxis>().Count(a => a.Position == AxisPosition.Bottom), Is.EqualTo(1),
                "just the hours");

            // A night crosses midnight, so it touches two dates - but naming them says nothing the hours have not.
            var night = new DateTime(2026, 9, 20, 20, 30, 0, DateTimeKind.Local);
            var overnight = ForecastChart.Build(null, night, night.AddHours(10), night, Array.Empty<DarkWindow>(), new ForecastChartColors());
            Assert.That(DayAxis.Days(night, night.AddHours(10)), Has.Count.EqualTo(2), "two dates all the same");
            Assert.That(overnight.Axes.OfType<DayAxis>(), Is.Empty, "still one night, still no captions");

            // A day or more of forecast is where telling them apart starts to matter.
            var long_ = ForecastChart.Build(null, night, night.AddHours(24), night, Array.Empty<DarkWindow>(), new ForecastChartColors());
            Assert.That(long_.Axes.OfType<DayAxis>(), Is.Not.Empty);
        }

        [Test]
        public void EachDayIsCaptionedAtTheMiddleOfItsVisiblePart() {
            // From is 15:30 on day one and To is 21:30 two days later, so three day periods are covered.
            var days = DayAxis.Days(From, To);
            Assert.That(days, Has.Count.EqualTo(3));

            // The partial first day is captioned mid-way through the sliver that is on screen, not at its midnight,
            // which is what keeps the caption on the chart at all.
            Assert.That(days[0].centre, Is.EqualTo(From + ((From.Date.AddDays(1) - From) / 2)));
            Assert.That(days[0].boundary, Is.Null, "its own midnight is off the left edge");
            Assert.That(days[1].centre, Is.EqualTo(From.Date.AddDays(1).AddHours(12)), "a whole day is captioned at noon");
            Assert.That(days[1].boundary, Is.EqualTo(From.Date.AddDays(1)), "and its midnight is a tick between the days");
            foreach (var day in days) {
                Assert.That(day.centre, Is.InRange(From, To));
            }
        }

        [Test]
        public void ASliverOfADayGetsTheShortName() {
            var full = TimeSpan.FromHours(24);
            var sliver = TimeSpan.FromMinutes(30);
            var day = new DateTime(2026, 9, 17, 0, 0, 0, DateTimeKind.Local);

            Assert.That(DayAxis.Name(day, sliver), Is.EqualTo(day.ToString("ddd")), "no day number in a sliver");
            Assert.That(DayAxis.Name(day, full), Does.Contain(day.Day.ToString()), "a full day keeps the date");
        }

        [Test]
        public void DarkWindowsAreShadedAndClippedToRange() {
            var windows = new[] {
                new DarkWindow(Now.AddHours(-2), Now.AddHours(8)),
                new DarkWindow(Now.AddHours(44), Now.AddHours(60)),
                new DarkWindow(To.AddHours(5), To.AddHours(9))
            };
            var model = Build(windows);
            var shades = model.Annotations.OfType<RectangleAnnotation>().Where(a => Equals(a.Tag, ForecastChart.DarkWindowTag)).ToList();
            Assert.That(shades, Has.Count.EqualTo(2), "the window entirely after the range must be dropped");
            Assert.That(shades[1].MaximumX, Is.EqualTo(DateTimeAxis.ToDouble(To)).Within(1e-9), "a window overrunning the range is clipped");
            var past = model.Annotations.OfType<RectangleAnnotation>().Single(a => Equals(a.Tag, ForecastChart.PastTag));
            Assert.That(past.MaximumX, Is.EqualTo(DateTimeAxis.ToDouble(Now)).Within(1e-9), "the past is dimmed up to now");
        }

        [Test]
        public void OnlyNowIsMarked_NoThresholdLine() {
            var model = Build();
            var lines = model.Annotations.OfType<LineAnnotation>().ToList();
            Assert.That(lines.Any(l => l.Type == LineAnnotationType.Vertical && l.Text == "now"), Is.True);
            Assert.That(lines.Any(l => l.Type == LineAnnotationType.Horizontal && !Equals(l.Tag, ForecastChart.DayRuleTag)), Is.False,
                "the threshold line was removed; the only horizontal lines left are the day rules");
        }

        [Test]
        public void SeriesCoverPastAndFutureHours() {
            var model = Build(snapshot: Snapshot());
            var cloud = model.Series.OfType<AreaSeries>().First();
            var precip = model.Series.OfType<LineSeries>().First();
            Assert.That(cloud.Points, Is.Not.Empty);
            Assert.That(precip.Points, Has.Count.EqualTo(cloud.Points.Count));
            Assert.That(cloud.Points.Min(p => p.X), Is.LessThan(DateTimeAxis.ToDouble(Now)), "past hours are plotted too");
            Assert.That(cloud.Points.Max(p => p.X), Is.GreaterThan(DateTimeAxis.ToDouble(Now)));
            Assert.That(cloud.Points.All(p => p.X >= DateTimeAxis.ToDouble(From) && p.X <= DateTimeAxis.ToDouble(To)), Is.True);
        }

        // OxyPlot attaches a PlotModel to a single PlotView, so the options page and each condition must each get
        // their own instance. Sharing one would leave every view but the last blank.
        [Test]
        public void EachBuildReturnsItsOwnModel() {
            var a = Build();
            var b = Build();
            Assert.That(a, Is.Not.SameAs(b));
            Assert.That(a.Series[0], Is.Not.SameAs(b.Series[0]));
            Assert.That(a.Axes[0], Is.Not.SameAs(b.Axes[0]));
        }

        [Test]
        public void ShorterWindowStillProducesTheFullFurniture() {
            var now = Now;
            // Sixteen hours: shorter than a day, so the hours carry it and there are no day captions.
            var model = ForecastChart.Build(Snapshot(), now.AddHours(-2), now.AddHours(14), now, Array.Empty<DarkWindow>(), new ForecastChartColors());
            Assert.That(model.Axes, Has.Count.EqualTo(2), "percent and hours");
            Assert.That(model.Axes.OfType<DayAxis>(), Is.Empty);
            Assert.That(model.Annotations.OfType<LineAnnotation>().Any(l => l.Text == "now"), Is.True);
        }

        [Test]
        public void Sparkline_IsBareAndFillsItsBox() {
            var model = ForecastChart.BuildSparkline(Snapshot(), From, To, Now, new[] { new DarkWindow(Now, Now.AddHours(8)) }, new ForecastChartColors());

            Assert.That(model.Axes.All(a => !a.IsAxisVisible), Is.True, "no axes in a thumbnail");
            Assert.That(model.PlotMargins.Left, Is.Zero);
            Assert.That(model.PlotMargins.Bottom, Is.Zero);
            Assert.That(model.Padding.Left, Is.Zero);
            Assert.That(model.PlotAreaBorderThickness.Left, Is.Zero, "no frame");

            // What it keeps: the cloud silhouette, the night bands and where 'now' is.
            Assert.That(model.Series.OfType<AreaSeries>().Single().Points, Is.Not.Empty);
            Assert.That(model.Annotations.OfType<RectangleAnnotation>().Count(a => Equals(a.Tag, ForecastChart.DarkWindowTag)), Is.EqualTo(1));
            Assert.That(model.Annotations.OfType<LineAnnotation>().Count(l => l.Type == LineAnnotationType.Vertical), Is.EqualTo(1));

            // What it drops, because it cannot be read at 22 pixels high.
            Assert.That(model.Annotations.OfType<TextAnnotation>(), Is.Empty, "no day labels");
            Assert.That(model.Axes.OfType<DayAxis>(), Is.Empty, "no day axis either");
            // AreaSeries derives from LineSeries, so the precipitation line has to be identified by exclusion.
            Assert.That(model.Series.OfType<LineSeries>().Where(s => s is not AreaSeries), Is.Empty, "no precipitation line");
        }

        [Test]
        public void Sparkline_AndFullChartAreSeparateModels() {
            var spark = ForecastChart.BuildSparkline(Snapshot(), From, To, Now, Array.Empty<DarkWindow>(), new ForecastChartColors());
            var full = Build(snapshot: Snapshot());
            Assert.That(spark, Is.Not.SameAs(full));
            Assert.That(spark.Series[0], Is.Not.SameAs(full.Series[0]));
        }

        // The live trace is drawn as one series per run of readings sharing a colour, so its points have to be
        // gathered back up before they can be checked. Runs share their boundary point, which is dropped here.
        private static List<DataPoint> LivePoints(PlotModel model) {
            var runs = model.Series.OfType<LineSeries>().Where(s => Equals(s.Tag, ForecastChart.LiveTag))
                .OrderBy(s => s.Points.First().X).ToList();
            var points = new List<DataPoint>();
            foreach (var run in runs) {
                foreach (var point in run.Points) {
                    if (points.Count == 0 || !points[points.Count - 1].Equals(point)) {
                        points.Add(point);
                    }
                }
            }
            return points;
        }

        private static IEnumerable<LineSeries> LiveRuns(PlotModel model) {
            return model.Series.OfType<LineSeries>().Where(s => Equals(s.Tag, ForecastChart.LiveTag));
        }

        [Test]
        public void TheLiveTraceIsColouredByWhatItIsReading() {
            // The ramp is pinned at three points: green everywhere up to the threshold where the sky stops
            // counting as clear, orange halfway across the cloudy band, red on the threshold where it counts as
            // overcast. Both ends saturate, so a clear sky is never drawn part orange.
            Assert.That(ForecastChart.LiveColor(0, 20, 80, 0), Is.EqualTo(ForecastChart.Green), "a cloudless sky");
            Assert.That(ForecastChart.LiveColor(20, 20, 80, 0), Is.EqualTo(ForecastChart.Green), "the clear threshold is still clear");
            Assert.That(ForecastChart.LiveColor(50, 20, 80, 0), Is.EqualTo(ForecastChart.Orange), "halfway across the cloudy band");
            Assert.That(ForecastChart.LiveColor(80, 20, 80, 0), Is.EqualTo(ForecastChart.Red), "the overcast threshold");
            Assert.That(ForecastChart.LiveColor(100, 20, 80, 0), Is.EqualTo(ForecastChart.Red), "beyond it, saturated");

            // Below the clear threshold nothing moves - that is the point of it - and above it the colour blends
            // rather than stepping. Green is the channel that falls all the way along the ramp: red rises to
            // orange and then dips slightly into red, so it is not the one to measure the direction by.
            Assert.That(ForecastChart.LiveColor(5, 20, 80, 0), Is.EqualTo(ForecastChart.LiveColor(15, 20, 80, 0)),
                "two readings inside the clear band are the same colour");
            foreach (var pair in new[] { (25d, 45d), (30d, 60d) }) {
                var lower = ForecastChart.LiveColor(pair.Item1, 20, 80, 0);
                var upper = ForecastChart.LiveColor(pair.Item2, 20, 80, 0);
                Assert.That(upper, Is.Not.EqualTo(lower), $"{pair.Item1} and {pair.Item2} are different colours");
                Assert.That(upper.G, Is.LessThan(lower.G), "greener the clearer it is");
            }
            Assert.That(ForecastChart.LiveColor(45, 20, 80, 0).R, Is.GreaterThan(ForecastChart.LiveColor(25, 20, 80, 0).R),
                "and redder on the way to overcast");

            // Degrees run the same way round - colder is clearer - and saturate at the same two thresholds.
            Assert.That(ForecastChart.LiveColor(0, -10, 0), Is.EqualTo(ForecastChart.Red), "on the overcast threshold");
            Assert.That(ForecastChart.LiveColor(-10, -10, 0), Is.EqualTo(ForecastChart.Green), "on the clear threshold");
            Assert.That(ForecastChart.LiveColor(-20, -10, 0), Is.EqualTo(ForecastChart.Green), "and colder still");
            Assert.That(ForecastChart.LiveColor(-5, -10, 0), Is.EqualTo(ForecastChart.Orange), "halfway between the two");
            Assert.That(ForecastChart.LiveColor(-1, -10, 0).R, Is.GreaterThan(ForecastChart.Orange.R - 20),
                "close to overcast, close to red");

            // Without usable thresholds it falls back to one colour rather than painting nonsense.
            Assert.That(ForecastChart.LiveColor(50, double.NaN, 80), Is.EqualTo(ForecastChart.Amber));
            Assert.That(ForecastChart.LiveColor(50, 80, 20), Is.EqualTo(ForecastChart.Amber), "thresholds the wrong way round");
        }

        [Test]
        public void TheLiveTraceStaysUnbrokenAcrossAColourChange() {
            var from = Now.AddMinutes(-90);
            var points = new[] {
                new LivePoint(from.ToUniversalTime(), 0),
                new LivePoint(from.AddMinutes(30).ToUniversalTime(), 50),
                new LivePoint(from.AddMinutes(60).ToUniversalTime(), 100)
            };
            var model = ForecastChart.BuildLive(points, from, Now, PercentAxis(), new ForecastChartColors());
            var runs = LiveRuns(model).OrderBy(r => r.Points.First().X).ToList();

            Assert.That(runs, Has.Count.GreaterThan(1), "a reading crossing the zones changes colour");
            for (var i = 1; i < runs.Count; i++) {
                Assert.That(runs[i].Points.First(), Is.EqualTo(runs[i - 1].Points.Last()),
                    "each run picks up where the last left off, so the line has no gaps");
                Assert.That(runs[i].Color, Is.Not.EqualTo(runs[i - 1].Color));
            }
            Assert.That(LivePoints(model), Has.Count.EqualTo(3), "every sample is drawn exactly once");
        }

        [Test]
        public void LiveReadingIsOverlaidOnTheSameScaleAndClippedToTheRange() {
            var live = new[] {
                new LivePoint(From.AddHours(-3).ToUniversalTime(), 10),   // before the chart starts
                new LivePoint(From.AddHours(1).ToUniversalTime(), 40),
                new LivePoint(Now.ToUniversalTime(), 85)
            };
            var model = ForecastChart.Build(Snapshot(), From, To, Now, Array.Empty<DarkWindow>(), new ForecastChartColors(), live);

            var points = LivePoints(model);
            Assert.That(points, Has.Count.EqualTo(2), "samples before the window are dropped");
            Assert.That(points.Max(p => p.Y), Is.EqualTo(85));
            Assert.That(points.All(p => p.X >= DateTimeAxis.ToDouble(From)), Is.True);

            // Same axis as the forecast, so the two can be compared by eye.
            Assert.That(LiveRuns(model).All(r => r.XAxisKey == ForecastChart.HourAxisKey), Is.True);

            // Percent shares the forecast's own axis: no second axis, no axis key on the series.
            Assert.That(LiveRuns(model).All(r => r.YAxisKey == null), Is.True);
            Assert.That(model.Axes.OfType<LinearAxis>().Any(a => a.Position == AxisPosition.Right), Is.False);
        }

        [Test]
        public void EachDegreeOnTheScaleIsLabelledInTheColourItMeans() {
            var reading = new[] { new LivePoint(Now.ToUniversalTime(), -11.4) };
            var model = ForecastChart.Build(Snapshot(), From, To, Now, Array.Empty<DarkWindow>(),
                new ForecastChartColors(), reading, null, ForecastChart.LiveDegreeAxis(reading, -15, -5));

            var scale = model.Axes.OfType<DegreeAxis>().Single();
            Assert.That(scale.Position, Is.EqualTo(AxisPosition.Left));
            Assert.That(scale.ClearTo, Is.EqualTo(-15));
            Assert.That(scale.OvercastFrom, Is.EqualTo(-5));

            // The labels are drawn by the axis itself, one colour each - a single TextColor for the lot is what made
            // the whole scale read as clear whatever the temperature. The base class's own are left invisible.
            Assert.That(scale.TextColor, Is.EqualTo(OxyColors.Transparent));
            Assert.That(ForecastChart.LiveColor(-25, scale.ClearTo, scale.OvercastFrom), Is.EqualTo(ForecastChart.Green));
            Assert.That(ForecastChart.LiveColor(-15, scale.ClearTo, scale.OvercastFrom), Is.EqualTo(ForecastChart.Green),
                "the clear threshold reads as clear, not as a warning");
            Assert.That(ForecastChart.LiveColor(-10, scale.ClearTo, scale.OvercastFrom), Is.EqualTo(ForecastChart.Orange),
                "halfway across the cloudy band");
            Assert.That(ForecastChart.LiveColor(-5, scale.ClearTo, scale.OvercastFrom), Is.EqualTo(ForecastChart.Red));

            // And they sit exactly where the invisible ones do, so the axis reserves the right amount of room.
            Assert.That(scale.LabelDistance, Is.EqualTo(scale.MajorTickSize + scale.AxisTickToLabelDistance));
        }

        // The imaging panel: the degree scale only when the panel is wide enough to spare it, decided from the width
        // the chart is actually drawn at.
        [TestCase(500, false)]
        [TestCase(900, true)]
        public void TheDegreeScaleNeedsTheWidthToShow(int width, bool shown) {
            var reading = new[] { new LivePoint(Now.ToUniversalTime(), -11.4) };
            var model = (ForecastPlotModel)ForecastChart.Build(Snapshot(), From, To, Now, Array.Empty<DarkWindow>(),
                new ForecastChartColors(), reading, null, ForecastChart.LiveDegreeAxis(reading, -15, -5));
            model.DegreeAxisMinWidth = 700;

            var svg = new OxyPlot.SvgExporter { Width = width, Height = 200 }.ExportToString(model);

            Assert.That(model.Axes.OfType<DegreeAxis>().Single().IsAxisVisible, Is.EqualTo(shown));
            Assert.That(svg.Contains("°C"), Is.EqualTo(shown));

            // Degrees left and percent right while the scale shows; percent back on the left when it does not.
            Assert.That(ValueAxis(model).Position, Is.EqualTo(shown ? AxisPosition.Right : AxisPosition.Left));
            Assert.That(model.PlotMargins.Left, Is.EqualTo(shown ? ForecastChart.DegreeLabelWidth : ForecastChart.PercentLabelWidth));
            Assert.That(model.PlotMargins.Right, Is.EqualTo(shown ? ForecastChart.PercentLabelWidth : ForecastChart.NoDegreeAxisRightMargin));
        }

        [Test]
        public void ElsewhereTheDegreeScaleIsAlwaysShown() {
            var reading = new[] { new LivePoint(Now.ToUniversalTime(), -11.4) };
            var model = ForecastChart.Build(Snapshot(), From, To, Now, Array.Empty<DarkWindow>(),
                new ForecastChartColors(), reading, null, ForecastChart.LiveDegreeAxis(reading, -15, -5));

            var svg = new OxyPlot.SvgExporter { Width = 300, Height = 200 }.ExportToString(model);

            Assert.That(svg.Contains("°C"), Is.True);
        }

        [Test]
        public void TheDegreeScaleIsLabelledInDegrees() {
            var reading = new[] { new LivePoint(Now.ToUniversalTime(), -11.4) };
            var axis = ForecastChart.LiveDegreeAxis(reading, -15, -5);
            Assert.That(string.Format(System.Globalization.CultureInfo.InvariantCulture, axis.LabelFormat, -11.4),
                Is.EqualTo("-11.4 °C"));

            var model = ForecastChart.Build(Snapshot(), From, To, Now, Array.Empty<DarkWindow>(),
                new ForecastChartColors(), reading, null, axis);
            Assert.That(model.PlotMargins.Left, Is.EqualTo(ForecastChart.DegreeLabelWidth),
                "room for the widest label, which was being clipped at the panel edge");
        }

        [Test]
        public void LiveOverlayInDegrees_GetsItsOwnAxisOnTheLeft() {
            var live = new[] { new LivePoint(Now.ToUniversalTime(), -18.5) };
            var axis = ForecastChart.LiveDegreeAxis(live, -5, 0);
            var model = ForecastChart.Build(Snapshot(), From, To, Now, Array.Empty<DarkWindow>(), new ForecastChartColors(), live, null, axis);

            var degrees = model.Axes.OfType<DegreeAxis>().Single();
            Assert.That(degrees.Position, Is.EqualTo(AxisPosition.Left));
            Assert.That(degrees.Key, Is.EqualTo(ForecastChart.LiveAxisKey));
            Assert.That(degrees.Minimum, Is.EqualTo(axis.Minimum).Within(1e-9));
            Assert.That(degrees.Maximum, Is.EqualTo(axis.Maximum).Within(1e-9));
            Assert.That(ValueAxis(model).Position, Is.EqualTo(AxisPosition.Right));

            // The reading is plotted in degrees, against that axis rather than the percent one.
            Assert.That(LiveRuns(model).All(r => r.YAxisKey == ForecastChart.LiveAxisKey), Is.True);
            Assert.That(LivePoints(model).Single().Y, Is.EqualTo(-18.5));

            // The percent axis is untouched, so the forecast still reads the same.
            Assert.That(ValueAxis(model).Maximum, Is.EqualTo(ForecastChart.YMaximum));
        }

        // The thresholds default to -5 and 0 while a clear sky reads near -20: an axis derived from the thresholds
        // alone put the whole curve off the bottom of the plot.
        [Test]
        public void SecondaryAxis_CoversReadingsFarOutsideTheThresholds() {
            var live = new[] {
                new LivePoint(Now.AddHours(-2).ToUniversalTime(), -20),
                new LivePoint(Now.ToUniversalTime(), -24.5)
            };
            var axis = ForecastChart.LiveDegreeAxis(live, -5, 0);

            Assert.That(axis.Minimum, Is.LessThanOrEqualTo(-24.5), "the coldest reading is inside the axis");
            Assert.That(axis.Maximum, Is.GreaterThanOrEqualTo(0), "so are both thresholds");
        }

        [Test]
        public void SecondaryAxis_IsNotOfferedWithoutReadings() {
            Assert.That(ForecastChart.LiveDegreeAxis(null, -5, 0), Is.Null);
            Assert.That(ForecastChart.LiveDegreeAxis(Array.Empty<LivePoint>(), -5, 0), Is.Null);
        }

        // A fixed 3-hourly step collided with itself in a narrow panel; the axis now picks a step that fits.
        [Test]
        public void HourLabels_AreSpacedByAvailableWidthRatherThanAFixedStep() {
            var hours = Build(snapshot: Snapshot()).Axes.OfType<DateTimeAxis>().Single(a => a.Key == ForecastChart.HourAxisKey);
            Assert.That(hours, Is.InstanceOf<HourAxis>(), "the ladder with two- and three-hourly steps");
            Assert.That(hours.MajorStep, Is.NaN.Or.EqualTo(0), "no hard-coded step");
            Assert.That(hours.IntervalLength, Is.EqualTo(ForecastChart.HourLabelWidth));
        }

        private const double Hour = 1d / 24d;

        // OxyPlot's own ladder goes one hour then four, so a 12-hour night that cannot fit 12 labels was handed
        // four-hourly ticks when three- or two-hourly would have fitted perfectly well.
        [TestCase(12d, 5d, 3d, Description = "room for 5 labels over 12 hours: three-hourly")]
        [TestCase(12d, 7d, 2d, Description = "room for 7: two-hourly")]
        [TestCase(12d, 13d, 1d, Description = "room for 13: the base class already said hourly")]
        public void HourAxis_FillsInTheStepsOxyPlotSkips(double rangeHours, double maxIntervalCount, double expectedHours) {
            var baseInterval = maxIntervalCount > rangeHours ? Hour : 4 * Hour;
            var chosen = HourAxis.ChooseInterval(baseInterval, rangeHours * Hour, maxIntervalCount);
            Assert.That(chosen, Is.EqualTo(expectedHours * Hour).Within(1e-9));
        }

        [Test]
        public void HourAxis_NeverCoarsensWhatTheBaseClassChose() {
            // Nothing fits, so the base class's own decision stands rather than being replaced by a finer step.
            Assert.That(HourAxis.ChooseInterval(4 * Hour, 48 * Hour, 3), Is.EqualTo(4 * Hour).Within(1e-9));

            // A coarser base step than any candidate is left alone too.
            Assert.That(HourAxis.ChooseInterval(12 * Hour, 48 * Hour, 2), Is.EqualTo(12 * Hour).Within(1e-9));
        }

        [Test]
        public void NoLiveSamples_MeansNoLiveSeries() {
            Assert.That(Build(snapshot: Snapshot()).Series.Any(s => Equals(s.Tag, ForecastChart.LiveTag)), Is.False);
            var empty = ForecastChart.Build(Snapshot(), From, To, Now, Array.Empty<DarkWindow>(), new ForecastChartColors(), Array.Empty<LivePoint>());
            Assert.That(empty.Series.Any(s => Equals(s.Tag, ForecastChart.LiveTag)), Is.False);
        }

        [Test]
        public void LiveChart_ShowsTheReadingAgainstLabelledThresholdBands() {
            var from = Now.AddMinutes(-90);
            var points = new[] {
                new LivePoint(from.AddMinutes(-30).ToUniversalTime(), 5),  // older than the window
                new LivePoint(from.AddMinutes(10).ToUniversalTime(), 12),
                new LivePoint(Now.ToUniversalTime(), 64)
            };
            var model = ForecastChart.BuildLive(points, from, Now, PercentAxis(), new ForecastChartColors());

            Assert.That(LivePoints(model), Has.Count.EqualTo(2), "samples older than the window are dropped");

            var clear = model.Annotations.OfType<RectangleAnnotation>().Single(a => Equals(a.Tag, ForecastChart.ClearBandTag));
            var cloudy = model.Annotations.OfType<RectangleAnnotation>().Single(a => Equals(a.Tag, ForecastChart.CloudyBandTag));
            var overcast = model.Annotations.OfType<RectangleAnnotation>().Single(a => Equals(a.Tag, ForecastChart.OvercastBandTag));

            // The three zones meet exactly at the thresholds, leaving no unaccounted-for gap in the chart.
            Assert.That(clear.MaximumY, Is.EqualTo(20), "the clear zone ends at the threshold");
            Assert.That(cloudy.MinimumY, Is.EqualTo(20), "cloudy takes over where clear stops");
            Assert.That(cloudy.MaximumY, Is.EqualTo(80), "and runs to the overcast threshold");
            Assert.That(overcast.MinimumY, Is.EqualTo(80), "the overcast zone starts at its threshold");
            Assert.That(clear.Text, Is.EqualTo("Clear"), "zones are named, not described by their numbers");
            Assert.That(cloudy.Text, Is.EqualTo("Cloudy"));
            Assert.That(overcast.Text, Is.EqualTo("Overcast"));
            Assert.That(clear.Fill, Is.Not.EqualTo(cloudy.Fill), "and each has its own colour");
            Assert.That(cloudy.Fill, Is.Not.EqualTo(overcast.Fill));

            // A rectangle annotation anchors its text at the rectangle's centre, so centring on both axes puts each
            // name across the middle of the plot and in the middle of its own zone.
            foreach (var zone in new[] { clear, cloudy, overcast }) {
                Assert.That(zone.TextHorizontalAlignment, Is.EqualTo(OxyPlot.HorizontalAlignment.Center), zone.Text);
                Assert.That(zone.TextVerticalAlignment, Is.EqualTo(OxyPlot.VerticalAlignment.Middle), zone.Text);
            }

            var time = model.Axes.OfType<DateTimeAxis>().Single();
            Assert.That(time.StringFormat, Is.EqualTo("HH:mm"), "minutes matter on a 90 minute window");
            Assert.That(time.Minimum, Is.EqualTo(DateTimeAxis.ToDouble(from)).Within(1e-9));
        }

        [Test]
        public void EveryChartIsTransparentSoItFollowsWhateverThemeIsInUse() {
            // A painted background would have to be kept in step with the theme by hand, which is exactly what used
            // to leave the full-size charts black after a switch to the light theme.
            var live = ForecastChart.BuildLive(Array.Empty<LivePoint>(), Now.AddMinutes(-90), Now, PercentAxis(), new ForecastChartColors());
            var forecast = Build(snapshot: Snapshot());
            foreach (var model in new[] { live, forecast }) {
                Assert.That(model.Background, Is.EqualTo(OxyColors.Transparent));
                Assert.That(model.PlotAreaBackground, Is.EqualTo(OxyColors.Transparent));
            }
        }

        [Test]
        public void LiveChart_WithoutSamplesStillDrawsBandsAndAxes() {
            var model = ForecastChart.BuildLive(Array.Empty<LivePoint>(), Now.AddMinutes(-90), Now, PercentAxis(), new ForecastChartColors());
            Assert.That(LiveRuns(model), Is.Empty, "no reading, no line");
            Assert.That(model.Annotations.OfType<RectangleAnnotation>().ToList(), Has.Count.EqualTo(3));
            Assert.That(model.Axes, Has.Count.EqualTo(2));
        }

        // With sky temperature as the source the chart is in degrees, auto-scaled around the readings and thresholds.
        [Test]
        public void LiveChart_InTemperatureModeScalesToTheReadings() {
            var from = Now.AddMinutes(-90);
            var points = new[] {
                new LivePoint(from.AddMinutes(10).ToUniversalTime(), -21.5),
                new LivePoint(Now.ToUniversalTime(), -3.2)
            };
            var model = ForecastChart.BuildLive(points, from, Now, TemperatureAxis(), new ForecastChartColors());
            var y = ValueAxis(model);

            Assert.That(y.Minimum, Is.LessThan(-21.5), "the coldest reading fits with room to spare");
            Assert.That(y.Maximum, Is.GreaterThan(0), "so does the overcast threshold");
            Assert.That(y.LabelFormatter(-12.5), Does.Contain("C").And.Contain("-12.5"));

            var clear = model.Annotations.OfType<RectangleAnnotation>().Single(a => Equals(a.Tag, ForecastChart.ClearBandTag));
            Assert.That(clear.MaximumY, Is.EqualTo(-5), "clear is below the clear threshold, in degrees");
            Assert.That(clear.MinimumY, Is.EqualTo(y.Minimum), "and runs to the bottom of the axis");
        }

        [Test]
        public void ClearHoursAreShadedAsWindows() {
            var thresholds = new ForecastThresholds(20, 20, 80);
            // clear, clear, cloudy, clear  ->  one two-hour window and one one-hour window
            var startUtc = new DateTime(From.ToUniversalTime().Year, From.ToUniversalTime().Month, From.ToUniversalTime().Day, From.ToUniversalTime().Hour, 0, 0, DateTimeKind.Utc);
            var hours = new List<ForecastHour> {
                new ForecastHour(startUtc, 5, 0),
                new ForecastHour(startUtc.AddHours(1), 10, 0),
                new ForecastHour(startUtc.AddHours(2), 90, 0),
                new ForecastHour(startUtc.AddHours(3), 0, 0)
            };
            var snapshot = ForecastSnapshot.Success(DateTime.UtcNow, "x", 46.5, 6.6, hours);
            var night = new[] { new DarkWindow(From, To) };
            var model = ForecastChart.Build(snapshot, From, To, Now, night, new ForecastChartColors(), null, thresholds);

            var windows = model.Annotations.OfType<RectangleAnnotation>().Where(a => Equals(a.Tag, ForecastChart.ClearWindowTag)).ToList();
            Assert.That(windows, Has.Count.EqualTo(2), "consecutive clear hours merge into one window");
            Assert.That(windows[0].MinimumX, Is.EqualTo(DateTimeAxis.ToDouble(From)).Within(1e-9), "clipped to the chart start");
            Assert.That(windows[0].MaximumX, Is.EqualTo(DateTimeAxis.ToDouble(startUtc.AddHours(2).ToLocalTime())).Within(1e-9),
                "and runs to the start of the first cloudy hour");
        }

        [Test]
        public void ClearWindowsAreShadedOnlyWhereItIsDark() {
            var run = new[] { (start: Now, end: Now.AddHours(6)) };

            // A run straddling dawn keeps only the dark half; daylight hours are not an imaging window.
            var dawn = ForecastChart.WithinNight(run, new[] { new DarkWindow(Now.AddHours(-3), Now.AddHours(2)) });
            Assert.That(dawn, Has.Count.EqualTo(1));
            Assert.That(dawn[0].start, Is.EqualTo(Now));
            Assert.That(dawn[0].end, Is.EqualTo(Now.AddHours(2)));

            // A run split by a day between two nights is shaded as the two dark pieces it really is.
            var split = ForecastChart.WithinNight(run, new[] {
                new DarkWindow(Now.AddHours(-1), Now.AddHours(1)),
                new DarkWindow(Now.AddHours(4), Now.AddHours(9))
            });
            Assert.That(split, Has.Count.EqualTo(2));
            Assert.That(split[1].start, Is.EqualTo(Now.AddHours(4)));
            Assert.That(split[1].end, Is.EqualTo(Now.AddHours(6)));

            // Entirely in daylight, or with no night at all, nothing is shaded.
            Assert.That(ForecastChart.WithinNight(run, new[] { new DarkWindow(Now.AddHours(8), Now.AddHours(10)) }), Is.Empty);
            Assert.That(ForecastChart.WithinNight(run, Array.Empty<DarkWindow>()), Is.Empty);
        }

        [Test]
        public void WithoutThresholdsNoClearWindowsAreDrawn() {
            Assert.That(Build(snapshot: Snapshot()).Annotations.OfType<RectangleAnnotation>().Any(a => Equals(a.Tag, ForecastChart.ClearWindowTag)), Is.False);
        }

        // The plot has to show the number the verdicts are based on, or the chart and the state disagree on screen.
        [Test]
        public void ChartPlotsTheChosenCloudMetricNotTheModelTotal() {
            var startUtc = new DateTime(From.ToUniversalTime().Year, From.ToUniversalTime().Month, From.ToUniversalTime().Day, From.ToUniversalTime().Hour, 0, 0, DateTimeKind.Utc);
            var hours = new List<ForecastHour> { new ForecastHour(startUtc.AddHours(1), 47, 0, 0, 0, 0) };
            var snapshot = ForecastSnapshot.Success(DateTime.UtcNow, "x", 46.5, 6.6, hours);

            var layers = ForecastChart.Build(snapshot, From, To, Now, Array.Empty<DarkWindow>(), new ForecastChartColors(), null,
                new ForecastThresholds(20, 20, 80, true, CloudCoverMetric.CombinedLayers));
            Assert.That(layers.Series.OfType<AreaSeries>().First().Points[0].Y, Is.EqualTo(0), "layers say clear");

            var total = ForecastChart.Build(snapshot, From, To, Now, Array.Empty<DarkWindow>(), new ForecastChartColors(), null,
                new ForecastThresholds(20, 20, 80, true, CloudCoverMetric.ModelTotal));
            Assert.That(total.Series.OfType<AreaSeries>().First().Points[0].Y, Is.EqualTo(47), "the model total says otherwise");

            var sparkline = ForecastChart.BuildSparkline(snapshot, From, To, Now, Array.Empty<DarkWindow>(), new ForecastChartColors(),
                new ForecastThresholds(20, 20, 80, true, CloudCoverMetric.CombinedLayers));
            Assert.That(sparkline.Series.OfType<AreaSeries>().First().Points[0].Y, Is.EqualTo(0), "the thumbnail agrees with the chart");
        }

        [Test]
        public void FailedSnapshotYieldsEmptySeriesButStillAChart() {
            var model = ForecastChart.Build(ForecastSnapshot.Failure(DateTime.UtcNow, "best_match", 0, 0, "offline"), From, To, Now, Array.Empty<DarkWindow>(), new ForecastChartColors());
            Assert.That(model.Series.OfType<AreaSeries>().First().Points, Is.Empty);
            Assert.That(model.Axes, Has.Count.EqualTo(3), "percent, hours and days, even with nothing to draw");
        }
    }
}
