using NINA.Plugin.ClearOMeter.DarkTime;
using NINA.Plugin.ClearOMeter.Settings;
using OxyPlot;
using OxyPlot.Annotations;
using OxyPlot.Axes;
using OxyPlot.Series;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace NINA.Plugin.ClearOMeter.Forecast {

    public readonly record struct LivePoint(DateTime Utc, double Value);

    // How the live chart should be scaled and banded: cloud cover in percent, or sky temperature in degrees.
    public sealed class LiveAxisSpec {
        // The value that counts as perfectly clear, where the colour ramp starts green. Zero on a percent scale;
        // left unset in degrees, which has no natural floor, and then derived from the thresholds.
        public double Clearest { get; init; } = double.NaN;

        public double Minimum { get; init; } = double.NaN;      // NaN = fit the data
        public double Maximum { get; init; } = double.NaN;
        public double ClearFrom { get; init; } = double.NaN;    // band that counts as clear
        public double ClearTo { get; init; } = double.NaN;
        public double OvercastFrom { get; init; } = double.NaN; // band that counts as overcast
        public double OvercastTo { get; init; } = double.NaN;
        public string LabelFormat { get; init; } = "{0:0}%";
    }

    // The axis the forecast chart's live overlay is drawn against when the live source reads in degrees
    // rather than percent. Minimum and Maximum are the temperatures that map to the two ends of the percent axis, so
    // the measured line sits exactly where its cloud-cover equivalent would and both lines read against one grid.
    // Null when the live source already reads percent: then the overlay shares the forecast's own axis.
    public sealed class LiveSecondaryAxis {
        public double Minimum { get; init; }
        public double Maximum { get; init; }
        public string LabelFormat { get; init; } = "{0:0.0} °C";

        // The same two thresholds on this axis's own scale, so the trace drawn against it can be coloured by what
        // it is reading rather than by the percent thresholds, which mean nothing in degrees.
        public double ClearTo { get; init; } = double.NaN;
        public double OvercastFrom { get; init; } = double.NaN;
    }

    public sealed class ForecastChartColors {
        public OxyColor Primary { get; init; } = OxyColors.White;
        public OxyColor Secondary { get; init; } = OxyColors.Gray;
        public OxyColor Border { get; init; } = OxyColors.Gray;

        // Same grey N.I.N.A.'s altitude chart uses to shade twilight.
        public OxyColor Night { get; init; } = OxyColor.FromArgb(0x50, 0x73, 0x73, 0x7E);

        // The live line has to stand apart from the forecast, in both light and dark themes.
        public OxyColor Live { get; init; } = OxyColor.FromRgb(0xF0, 0xB4, 0x29);

        // Hours the forecast calls clear, shaded like the night bands but in green.
        public OxyColor ClearWindow { get; init; } = OxyColor.FromArgb(0x38, 0x4C, 0xAF, 0x50);

        // The three zones of the live chart: where a reading lands is what the state means. Kept faint so the
        // reading itself stays the thing you look at.
        public OxyColor ClearZone { get; init; } = OxyColor.FromArgb(0x30, 0x4C, 0xAF, 0x50);
        public OxyColor CloudyZone { get; init; } = OxyColor.FromArgb(0x30, 0xFF, 0x98, 0x00);
        public OxyColor OvercastZone { get; init; } = OxyColor.FromArgb(0x30, 0xF4, 0x43, 0x36);
    }

    // A second bottom axis carrying day names under the hour labels. OxyPlot draws a tick label at a tick value, so a
    // plain date axis can only caption a day at its own midnight - on the boundary between two days, belonging to
    // neither. Choosing the tick values directly puts each caption in the middle of the part of that day actually on
    // screen, which is where it reads as a caption rather than as a marker, and it still works for the partial days
    // at both ends of the range.
    public sealed class DayAxis : DateTimeAxis {

        // Below this visible width a day gets the short name, so a sliver of a day cannot overflow into its neighbour.
        public static readonly TimeSpan NarrowDay = TimeSpan.FromHours(4);

        public override void GetTickValues(out IList<double> majorLabelValues, out IList<double> majorTickValues, out IList<double> minorTickValues) {
            majorLabelValues = new List<double>();
            majorTickValues = new List<double>();
            minorTickValues = new List<double>();
            foreach (var (centre, boundary) in Days(ToDateTime(ActualMinimum), ToDateTime(ActualMaximum))) {
                majorLabelValues.Add(ToDouble(centre));
                if (boundary.HasValue) {
                    majorTickValues.Add(ToDouble(boundary.Value));   // the day boundary itself, as a tick between them
                }
            }
        }

        // The centre of each day's visible span, and the boundary that opens it when that boundary is on screen.
        public static IReadOnlyList<(DateTime centre, DateTime? boundary)> Days(DateTime from, DateTime to) {
            var days = new List<(DateTime, DateTime?)>();
            for (var day = from.Date; day < to; day = day.AddDays(1)) {
                var start = day < from ? from : day;
                var end = day.AddDays(1) > to ? to : day.AddDays(1);
                if (end <= start) {
                    continue;
                }
                days.Add((start + ((end - start) / 2), day >= from ? day : (DateTime?)null));
            }
            return days;
        }

        public static string Name(DateTime day, TimeSpan visible) {
            return day.ToString(visible < NarrowDay ? "ddd" : "ddd d MMM", CultureInfo.CurrentCulture);
        }
    }

    // The scale for a sky-temperature overlay, with every label drawn in the colour that temperature
    // means: green where the sky counts as clear, red where it counts as overcast, blending between. The scale then
    // reads as a key to the trace instead of a column of numbers, and says at a glance which readings are which.
    //
    // OxyPlot gives an axis one TextColor for all of its labels, so the labels are drawn here and the base class's
    // own are made transparent - it still measures them, so the layout and spacing are unchanged.
    public sealed class DegreeAxis : OxyPlot.Axes.LinearAxis {
        public double ClearTo { get; set; } = double.NaN;
        public double OvercastFrom { get; set; } = double.NaN;
        public double Clearest { get; set; } = double.NaN;

        // Exactly where the base class would have put the text: past the tick marks, then its own label gap. Worked
        // out rather than guessed, so the coloured labels land on the invisible ones and the layout is unchanged.
        public double LabelDistance =>
            (TickStyle == TickStyle.Outside || TickStyle == TickStyle.Crossing ? MajorTickSize : 0d)
            + AxisTickToLabelDistance;

        public override void Render(IRenderContext rc, int pass) {
            base.Render(rc, pass);
            if (pass != 1 || PlotModel == null || !IsAxisVisible) {
                return;
            }

            GetTickValues(out var labelValues, out _, out _);
            var font = Font ?? PlotModel.DefaultFont;
            var size = double.IsNaN(FontSize) ? PlotModel.DefaultFontSize : FontSize;
            var left = Position == AxisPosition.Left;
            var x = left ? PlotModel.PlotArea.Left - LabelDistance : PlotModel.PlotArea.Right + LabelDistance;
            foreach (var value in labelValues) {
                if (value < ActualMinimum || value > ActualMaximum) {
                    continue;
                }
                rc.DrawText(
                    new ScreenPoint(x, Transform(value)),
                    FormatValue(value),
                    ForecastChart.LiveColor(value, ClearTo, OvercastFrom, Clearest),
                    font, size, FontWeight,
                    0, left ? HorizontalAlignment.Right : HorizontalAlignment.Left, VerticalAlignment.Middle);
            }
        }
    }

    // A forecast chart that drops its sky-temperature scale when it is drawn too narrow to spare the room. Decided on
    // every render from the width actually given, so resizing a panel shows or hides the scale without a rebuild.
    // The live line keeps its place either way: an axis that is not drawn still maps the values.
    public sealed class ForecastPlotModel : PlotModel {
        // Zero: the scale is always shown.
        public double DegreeAxisMinWidth { get; set; }

        protected override void RenderOverride(IRenderContext rc, OxyRect rect) {
            ForecastChart.LayOutValueAxes(this, rect.Width >= DegreeAxisMinWidth);
            base.RenderOverride(rc, rect);
        }
    }

    // Builds the forecast chart model in code rather than XAML: axis keys, tiers, annotations and exact plot margins
    // are all compile-checked this way, and the margins are what keep the plot flush with the panel edges.
    public static class ForecastChart {
        public const string HourAxisKey = "hours";
        public const string LiveAxisKey = "live-degrees";
        public const string DarkWindowTag = "dark-window";
        public const string PastTag = "past";
        public const string DayRuleTag = "day-rule";
        public const string ClearWindowTag = "clear-window";
        public const string LiveTag = "live";
        public const string LiveNowTag = "live-now";
        public const string ClearBandTag = "clear-band";
        public const string CloudyBandTag = "cloudy-band";
        public const string OvercastBandTag = "overcast-band";

        public const string ClearZoneLabel = "Clear";
        public const string CloudyZoneLabel = "Cloudy";
        public const string OvercastZoneLabel = "Overcast";
        public const string DayLabelTag = "day-label";

        // A little headroom above 100 so a thick line at 100% cloud cover is not clipped by the frame.
        public const double YMaximum = 104d;

        // Just below zero, so a trace sitting at 0% - which is where a clear sky puts it - is drawn in full rather
        // than half-clipped by the frame and lost against the axis line. The axis labels start at 0%: the strip is
        // there for the line, not to be read.
        public const double YMinimum = -3d;

        // Room for the widest degrees label, "-15.0 °C", plus the tick it sits beside. Too little and the first
        // character is clipped off the edge of the panel.
        public const double DegreeLabelWidth = 62d;

        // Room for "100%" and its tick.
        public const double PercentLabelWidth = 46d;

        // The side with no value axis: just enough that an hour label at the edge is not clipped.
        public const double NoDegreeAxisRightMargin = 12d;

        // With the sky-temperature overlay, degrees go on the left and percent on the right: the live reading is what
        // is being watched, so its scale comes first. Without it - no overlay, or a panel too narrow to show it -
        // percent takes the left again, where every chart without an overlay has it.
        public static void LayOutValueAxes(PlotModel model, bool degreesShown) {
            var degrees = model.Axes.OfType<DegreeAxis>().FirstOrDefault();
            var percent = model.Axes.OfType<LinearAxis>().FirstOrDefault(a => !(a is DegreeAxis) && a.IsVertical());
            var bottom = model.PlotMargins.Bottom;
            var shown = degrees != null && degreesShown;
            if (degrees != null) {
                degrees.Position = AxisPosition.Left;
                degrees.IsAxisVisible = shown;
            }
            if (percent != null) {
                percent.Position = shown ? AxisPosition.Right : AxisPosition.Left;
            }
            model.PlotMargins = shown
                ? new OxyThickness(DegreeLabelWidth, 6, PercentLabelWidth, bottom)
                : new OxyThickness(PercentLabelWidth, 6, NoDegreeAxisRightMargin, bottom);
        }

        // Minimum pixels between two hour ticks. OxyPlot widens the step until the labels are at least this far apart,
        // so the same chart reads at options-page width and in a narrow dockable.
        public const double HourLabelWidth = 42d;

        // Below this visible width a day gets the short label, so a sliver of a day cannot overflow into its neighbour.
        public static readonly TimeSpan NarrowDay = TimeSpan.FromHours(4);

        // A chart shorter than this is one night or one day: the hours carry it, and the day names are noise.
        public static readonly TimeSpan DayCaptionsFrom = TimeSpan.FromDays(1);

        // The live reading over the last stretch of time, scaled and banded by the spec: cloud cover in percent, or
        // sky temperature in degrees when that is the configured source. Bands show which readings count as clear or
        // overcast, so the current state is readable without doing the conversion in your head.
        public static PlotModel BuildLive(
                IReadOnlyList<LivePoint> livePoints,
                DateTime fromLocal,
                DateTime toLocal,
                LiveAxisSpec spec,
                ForecastChartColors colors) {

            var model = new PlotModel {
                Background = OxyColors.Transparent,
                PlotAreaBackground = OxyColors.Transparent,
                PlotAreaBorderColor = colors.Border,
                IsLegendVisible = false,
                Padding = new OxyThickness(0),
                PlotMargins = new OxyThickness(52, 6, 12, 24)
            };

            var faint = OxyColor.FromAColor(60, colors.Primary);
            var (minimum, maximum) = Range(livePoints, spec);

            model.Axes.Add(new LinearAxis {
                Position = AxisPosition.Left,
                Minimum = minimum,
                Maximum = maximum,
                MinimumPadding = 0,
                MaximumPadding = 0,
                AxislineColor = colors.Primary,
                TextColor = colors.Primary,
                TicklineColor = colors.Secondary,
                MajorGridlineStyle = LineStyle.Dot,
                MajorGridlineColor = faint,
                IsPanEnabled = false,
                IsZoomEnabled = false,
                LabelFormatter = value => string.Format(CultureInfo.InvariantCulture, spec.LabelFormat, value)
            });
            model.Axes.Add(new DateTimeAxis {
                Key = HourAxisKey,
                Position = AxisPosition.Bottom,
                Minimum = DateTimeAxis.ToDouble(fromLocal),
                Maximum = DateTimeAxis.ToDouble(toLocal),
                IntervalType = DateTimeIntervalType.Minutes,
                StringFormat = "HH:mm",
                MinimumPadding = 0,
                MaximumPadding = 0,
                AxislineColor = colors.Primary,
                TextColor = colors.Primary,
                TicklineColor = colors.Secondary,
                MajorGridlineStyle = LineStyle.Dot,
                MajorGridlineColor = faint,
                IsPanEnabled = false,
                IsZoomEnabled = false
            });

            AddBand(model, fromLocal, toLocal, spec.ClearFrom, spec.ClearTo, minimum, maximum,
                colors.ClearZone, ClearBandTag, ClearZoneLabel, colors);
            AddBand(model, fromLocal, toLocal, spec.ClearTo, spec.OvercastFrom, minimum, maximum,
                colors.CloudyZone, CloudyBandTag, CloudyZoneLabel, colors);
            AddBand(model, fromLocal, toLocal, spec.OvercastFrom, spec.OvercastTo, minimum, maximum,
                colors.OvercastZone, OvercastBandTag, OvercastZoneLabel, colors);

            AddLiveTrace(model, livePoints, fromLocal, toLocal, spec.ClearTo, spec.OvercastFrom,
                HourAxisKey, null, "{2:HH:mm}  " + spec.LabelFormat.Replace("{0", "{4"), 2.5, spec.Clearest);

            return model;
        }

        // Where an hour is plotted: its own start, or the left edge when it began before the window. The hour the
        // window opens inside still has a value for the part that is visible, and leaving it out is what put an
        // empty slice at the left of the chart.
        private static DateTime Clip(ForecastHour hour, DateTime fromLocal) {
            var local = hour.StartUtc.ToLocalTime();
            return local < fromLocal ? fromLocal : local;
        }

        // How much of the day a label's own day has on screen, so a sliver at either edge gets the short name.
        private static TimeSpan DayWidth(DateTime centre, DateTime fromLocal, DateTime toLocal) {
            var day = centre.Date;
            var start = day < fromLocal ? fromLocal : day;
            var end = day.AddDays(1) > toLocal ? toLocal : day.AddDays(1);
            return end > start ? end - start : TimeSpan.Zero;
        }

        // Green up to the clear threshold, then green through orange to red as the reading crosses to overcast,
        // so the trace says what state it is in without the reader converting degrees or percent in their head.
        //
        // Both ends saturate at their threshold: anything at or below the clear threshold is clear, and is drawn
        // the one colour, rather than shading towards orange as it approaches. This reverses an earlier reading of
        // it, where orange sat on the clear threshold and green a whole cloudy band below, so that the boundary
        // would not be painted in the colour of a clear sky. On the chart that turned out to be the wrong way
        // round: a sky comfortably inside the clear band was drawn half orange, which reads as a warning when
        // nothing is wrong. The boundary is now where the colour starts to move, which is what a threshold means.
        public static OxyColor LiveColor(double value, double clearTo, double overcastFrom, double clearest = double.NaN) {
            if (double.IsNaN(value) || double.IsNaN(clearTo) || double.IsNaN(overcastFrom) || overcastFrom <= clearTo) {
                return Amber;
            }
            if (value <= clearTo) {
                return Green;
            }
            if (value >= overcastFrom) {
                return Red;
            }
            // Orange is the midpoint of the cloudy band rather than either edge, so both thresholds keep a full
            // half of the ramp and a run of readings between them does not come out as one flat colour.
            var across = (value - clearTo) / (overcastFrom - clearTo);
            return across <= 0.5d
                ? Blend(Green, Orange, 2d * across)
                : Blend(Orange, Red, 2d * (across - 0.5d));
        }

        public static readonly OxyColor Green = OxyColor.FromRgb(0x4C, 0xAF, 0x50);
        public static readonly OxyColor Orange = OxyColor.FromRgb(0xFF, 0x98, 0x00);
        public static readonly OxyColor Red = OxyColor.FromRgb(0xF4, 0x43, 0x36);
        public static readonly OxyColor Amber = OxyColor.FromRgb(0xF0, 0xB4, 0x29);

        private static OxyColor Blend(OxyColor from, OxyColor to, double t) {
            return OxyColor.FromRgb(
                (byte)Math.Round(from.R + ((to.R - from.R) * t)),
                (byte)Math.Round(from.G + ((to.G - from.G) * t)),
                (byte)Math.Round(from.B + ((to.B - from.B) * t)));
        }

        // One series per run of readings that share a colour, rather than one per point: the trace is drawn from a
        // few thousand samples, and a series each would cost far more than the gradient is worth. Consecutive runs
        // share their boundary point, so the line stays unbroken across a colour change.
        public const double SparklineStroke = 1.8;

        public static void AddLiveTrace(PlotModel model, IReadOnlyList<LivePoint> points, DateTime fromLocal, DateTime toLocal,
                double clearTo, double overcastFrom, string xAxisKey, string yAxisKey, string trackerFormat,
                double strokeThickness = 2.5, double clearest = double.NaN) {
            var visible = points == null
                ? new List<LivePoint>()
                : points.Where(p => p.Utc.ToLocalTime() >= fromLocal && p.Utc.ToLocalTime() <= toLocal).ToList();
            if (visible.Count == 0) {
                return;
            }

            LineSeries run = null;
            var runColor = OxyColors.Undefined;
            foreach (var point in visible) {
                var color = Quantise(LiveColor(point.Value, clearTo, overcastFrom, clearest));
                if (run == null || !color.Equals(runColor)) {
                    var previous = run;
                    run = new LineSeries {
                        XAxisKey = xAxisKey,
                        YAxisKey = yAxisKey,
                        Color = color,
                        StrokeThickness = strokeThickness,
                        LineStyle = LineStyle.Solid,
                        MarkerType = MarkerType.None,
                        TrackerFormatString = trackerFormat,
                        Tag = LiveTag
                    };
                    if (previous != null && previous.Points.Count > 0) {
                        run.Points.Add(previous.Points[previous.Points.Count - 1]);
                    }
                    runColor = color;
                    model.Series.Add(run);
                }
                run.Points.Add(new DataPoint(DateTimeAxis.ToDouble(point.Utc.ToLocalTime()), point.Value));
            }

            var latest = visible[visible.Count - 1];
            model.Series.Add(new LineSeries {
                XAxisKey = xAxisKey,
                YAxisKey = yAxisKey,
                LineStyle = LineStyle.None,
                MarkerType = MarkerType.Circle,
                MarkerSize = strokeThickness + 1.5,
                MarkerFill = LiveColor(latest.Value, clearTo, overcastFrom, clearest),
                MarkerStroke = OxyColors.Undefined,
                TrackerFormatString = trackerFormat,
                Tag = LiveNowTag,
                Points = { new DataPoint(DateTimeAxis.ToDouble(latest.Utc.ToLocalTime()), latest.Value) }
            });
        }

        // The colour of the newest reading in view, for the furniture that belongs to the trace - the degrees axis,
        // which is drawn in the trace's colour so it is obvious which line it scales. Amber when there is nothing to
        // read, which is the colour the trace itself falls back to.
        public static OxyColor LatestLiveColor(IReadOnlyList<LivePoint> points, DateTime fromLocal, DateTime toLocal,
                double clearTo, double overcastFrom) {
            if (points == null) {
                return Amber;
            }
            var latest = double.NaN;
            foreach (var point in points) {
                var local = point.Utc.ToLocalTime();
                if (local >= fromLocal && local <= toLocal) {
                    latest = point.Value;
                }
            }
            return double.IsNaN(latest) ? Amber : LiveColor(latest, clearTo, overcastFrom);
        }

        // Rounded to a step, so a trace that drifts by a fraction of a percent does not start a new series on every
        // sample while still reading as a gradient.
        public const int ColorSteps = 48;

        private static OxyColor Quantise(OxyColor color) {
            var step = (byte)(256 / ColorSteps);
            return OxyColor.FromRgb(
                (byte)(color.R / step * step),
                (byte)(color.G / step * step),
                (byte)(color.B / step * step));
        }

        // What the chart draws for an hour: the same number the decisions use, so the plot cannot disagree with the
        // verdicts. Without thresholds (no metric known) it falls back to the model total.
        private static double? CloudValue(ForecastHour hour, ForecastThresholds thresholds) {
            return thresholds == null ? hour.CloudCover : ForecastEvaluator.EffectiveCloud(hour, thresholds.Metric);
        }

        // The two numbers a night is worth summarising by: the unbroken clear stretch to plan the next exposure
        // around, and everything clear the night holds. The first is the stretch in progress, or the next one to
        // come - a stretch that ended hours ago is history, not something to point a telescope at.
        public static (double window, double total) ClearHoursSummary(
                IReadOnlyList<(DateTime start, DateTime end)> stretches, DateTime now) {
            var window = 0d;
            var total = 0d;
            foreach (var (start, end) in stretches) {
                total += (end - start).TotalHours;
                if (window == 0d && end > now) {
                    window = (end - start).TotalHours;
                }
            }
            return (window, total);
        }

        // Runs of consecutive clear hours inside the chart range, merged into single spans.
        public static IReadOnlyList<(DateTime start, DateTime end)> ClearStretches(
                ForecastSnapshot snapshot, DateTime fromLocal, DateTime toLocal, ForecastThresholds thresholds) {
            var spans = new List<(DateTime, DateTime)>();
            DateTime? runStart = null;
            DateTime? runEnd = null;
            foreach (var hour in snapshot.Hours) {
                var start = hour.StartUtc.ToLocalTime();
                var end = hour.EndUtc.ToLocalTime();
                if (end <= fromLocal || start >= toLocal) {
                    continue;
                }
                if (ForecastEvaluator.Classify(hour, thresholds) == SkyState.Clear) {
                    if (runStart == null || runEnd != start) {
                        if (runStart != null) {
                            spans.Add((runStart.Value, runEnd.Value));
                        }
                        runStart = start;
                    }
                    runEnd = end;
                } else if (runStart != null) {
                    spans.Add((runStart.Value, runEnd.Value));
                    runStart = null;
                    runEnd = null;
                }
            }
            if (runStart != null) {
                spans.Add((runStart.Value, runEnd.Value));
            }
            return spans
                .Select(s => (start: s.Item1 < fromLocal ? fromLocal : s.Item1, end: s.Item2 > toLocal ? toLocal : s.Item2))
                .Where(s => s.end > s.start)
                .ToList();
        }

        // Clear sky in daylight is not an imaging window, so only the dark part of a run is shaded. A run spanning
        // dawn is cut at it, and one entirely in daylight disappears. No dark window at all means nothing to shade.
        public static IReadOnlyList<(DateTime start, DateTime end)> WithinNight(
                IReadOnlyList<(DateTime start, DateTime end)> stretches, IReadOnlyList<DarkWindow> darkWindows) {
            var clipped = new List<(DateTime start, DateTime end)>();
            if (darkWindows == null) {
                return clipped;
            }
            foreach (var stretch in stretches) {
                foreach (var night in darkWindows) {
                    var start = stretch.start > night.Start ? stretch.start : night.Start;
                    var end = stretch.end < night.End ? stretch.end : night.End;
                    if (end > start) {
                        clipped.Add((start, end));
                    }
                }
            }
            return clipped;
        }

        private static void AddBand(PlotModel model, DateTime fromLocal, DateTime toLocal, double bandFrom, double bandTo,
                double axisMinimum, double axisMaximum, OxyColor fill, string tag, string label,
                ForecastChartColors colors) {
            if (double.IsNaN(bandFrom) && double.IsNaN(bandTo)) {
                return;
            }
            var lower = double.IsNaN(bandFrom) ? axisMinimum : Math.Max(bandFrom, axisMinimum);
            var upper = double.IsNaN(bandTo) ? axisMaximum : Math.Min(bandTo, axisMaximum);
            if (upper <= lower) {
                return;
            }
            model.Annotations.Add(new RectangleAnnotation {
                MinimumX = DateTimeAxis.ToDouble(fromLocal),
                MaximumX = DateTimeAxis.ToDouble(toLocal),
                MinimumY = lower,
                MaximumY = upper,
                Fill = fill,
                Layer = AnnotationLayer.BelowSeries,
                XAxisKey = HourAxisKey,
                Tag = tag,
                Text = label,
                TextColor = colors.Primary,
                TextHorizontalAlignment = HorizontalAlignment.Center,
                TextVerticalAlignment = VerticalAlignment.Middle
            });
        }

        private static void AddPoints(LineSeries series, IReadOnlyList<LivePoint> points, DateTime fromLocal, DateTime toLocal) {
            if (points == null) {
                return;
            }
            foreach (var point in points) {
                var local = point.Utc.ToLocalTime();
                if (local >= fromLocal && local <= toLocal) {
                    series.Points.Add(new DataPoint(DateTimeAxis.ToDouble(local), point.Value));
                }
            }
        }

        // Fixed range when the spec gives one (percent), otherwise fit the readings and the bands with a little air.
        // The right-hand degree axis for the forecast chart's live overlay, scaled the same way the live chart scales
        // its own: the readings and the two thresholds, padded. Deliberately not tied to the percent axis - the
        // thresholds can sit nowhere near what the sensor actually reads (they default to -5 and 0, a clear sky is
        // nearer -20), and an axis derived from them alone puts the whole curve off the bottom of the plot.
        public static LiveSecondaryAxis LiveDegreeAxis(IReadOnlyList<LivePoint> points, double clearAt, double overcastAt,
                string labelFormat = "{0:0.0} °C") {
            if (points == null || points.Count == 0) {
                return null;
            }
            var (minimum, maximum) = Range(points, new LiveAxisSpec { ClearTo = clearAt, OvercastFrom = overcastAt });
            return new LiveSecondaryAxis {
                Minimum = minimum,
                Maximum = maximum,
                LabelFormat = labelFormat,
                ClearTo = clearAt,
                OvercastFrom = overcastAt
            };
        }

        private static (double minimum, double maximum) Range(IReadOnlyList<LivePoint> points, LiveAxisSpec spec) {
            if (!double.IsNaN(spec.Minimum) && !double.IsNaN(spec.Maximum)) {
                return (spec.Minimum, spec.Maximum);
            }
            var values = new List<double>();
            if (points != null) {
                foreach (var p in points) {
                    values.Add(p.Value);
                }
            }
            foreach (var edge in new[] { spec.ClearTo, spec.OvercastFrom }) {
                if (!double.IsNaN(edge)) {
                    values.Add(edge);
                }
            }
            if (values.Count == 0) {
                return (0, 100);
            }
            var min = values[0];
            var max = values[0];
            foreach (var v in values) {
                min = Math.Min(min, v);
                max = Math.Max(max, v);
            }
            var pad = Math.Max(2d, (max - min) * 0.15);
            return (Math.Floor(min - pad), Math.Ceiling(max + pad));
        }

        // The live counterpart of the forecast thumbnail: the reading alone, with the clear band for reference.
        public static PlotModel BuildLiveSparkline(
                IReadOnlyList<LivePoint> livePoints,
                DateTime fromLocal,
                DateTime toLocal,
                LiveAxisSpec spec,
                ForecastChartColors colors) {

            var model = new PlotModel {
                Background = OxyColors.Transparent,
                PlotAreaBackground = OxyColors.Transparent,
                PlotAreaBorderThickness = new OxyThickness(0),
                IsLegendVisible = false,
                Padding = new OxyThickness(0),
                PlotMargins = new OxyThickness(0)
            };
            var (minimum, maximum) = Range(livePoints, spec);
            model.Axes.Add(new LinearAxis {
                Position = AxisPosition.Left,
                Minimum = minimum,
                Maximum = maximum,
                MinimumPadding = 0,
                MaximumPadding = 0,
                IsAxisVisible = false,
                IsPanEnabled = false,
                IsZoomEnabled = false
            });
            model.Axes.Add(new DateTimeAxis {
                Key = HourAxisKey,
                Position = AxisPosition.Bottom,
                Minimum = DateTimeAxis.ToDouble(fromLocal),
                Maximum = DateTimeAxis.ToDouble(toLocal),
                MinimumPadding = 0,
                MaximumPadding = 0,
                IsAxisVisible = false,
                IsPanEnabled = false,
                IsZoomEnabled = false
            });
            AddBand(model, fromLocal, toLocal, spec.ClearFrom, spec.ClearTo, minimum, maximum,
                colors.ClearZone, ClearBandTag, string.Empty, colors);
            AddBand(model, fromLocal, toLocal, spec.ClearTo, spec.OvercastFrom, minimum, maximum,
                colors.CloudyZone, CloudyBandTag, string.Empty, colors);
            AddBand(model, fromLocal, toLocal, spec.OvercastFrom, spec.OvercastTo, minimum, maximum,
                colors.OvercastZone, OvercastBandTag, string.Empty, colors);

            AddLiveTrace(model, livePoints, fromLocal, toLocal, spec.ClearTo, spec.OvercastFrom,
                HourAxisKey, null, null, SparklineStroke, spec.Clearest);
            return model;
        }

        // A thumbnail for a collapsed sequence block: the cloud-cover silhouette, night shading and a "now" mark, with
        // no axes, labels, margins or frame. Everything that needs room to be legible is left to the full chart.
        public static PlotModel BuildSparkline(
                ForecastSnapshot snapshot,
                DateTime fromLocal,
                DateTime toLocal,
                DateTime nowLocal,
                IReadOnlyList<DarkWindow> darkWindows,
                ForecastChartColors colors,
                ForecastThresholds thresholds = null) {

            var model = new PlotModel {
                Background = OxyColors.Transparent,
                PlotAreaBackground = OxyColors.Transparent,
                PlotAreaBorderThickness = new OxyThickness(0),
                IsLegendVisible = false,
                Padding = new OxyThickness(0),
                PlotMargins = new OxyThickness(0)
            };

            model.Axes.Add(new LinearAxis {
                Position = AxisPosition.Left,
                Minimum = 0,
                Maximum = 100,
                MinimumPadding = 0,
                MaximumPadding = 0,
                IsAxisVisible = false,
                IsPanEnabled = false,
                IsZoomEnabled = false
            });
            model.Axes.Add(new DateTimeAxis {
                Key = HourAxisKey,
                Position = AxisPosition.Bottom,
                Minimum = DateTimeAxis.ToDouble(fromLocal),
                Maximum = DateTimeAxis.ToDouble(toLocal),
                MinimumPadding = 0,
                MaximumPadding = 0,
                IsAxisVisible = false,
                IsPanEnabled = false,
                IsZoomEnabled = false
            });

            foreach (var window in darkWindows) {
                var start = window.Start < fromLocal ? fromLocal : window.Start;
                var end = window.End > toLocal ? toLocal : window.End;
                if (end <= start) {
                    continue;
                }
                model.Annotations.Add(new RectangleAnnotation {
                    MinimumX = DateTimeAxis.ToDouble(start),
                    MaximumX = DateTimeAxis.ToDouble(end),
                    MinimumY = 0,
                    MaximumY = 100,
                    Fill = colors.Night,
                    Layer = AnnotationLayer.BelowSeries,
                    XAxisKey = HourAxisKey,
                    Tag = DarkWindowTag
                });
            }

            var cloud = new AreaSeries {
                XAxisKey = HourAxisKey,
                Color = colors.Primary,
                Fill = OxyColor.FromAColor(70, colors.Primary),
                StrokeThickness = 1.5,
                ConstantY2 = 0
            };
            if (snapshot != null && snapshot.IsValid) {
                foreach (var hour in snapshot.Hours) {
                    var local = Clip(hour, fromLocal);
                    var value = CloudValue(hour, thresholds);
                    if (hour.EndUtc.ToLocalTime() <= fromLocal || local > toLocal || !value.HasValue) {
                        continue;
                    }
                    cloud.Points.Add(new DataPoint(DateTimeAxis.ToDouble(local), value.Value));
                }
            }
            model.Series.Add(cloud);

            model.Annotations.Add(new LineAnnotation {
                Type = LineAnnotationType.Vertical,
                X = DateTimeAxis.ToDouble(nowLocal),
                Color = OxyColor.FromAColor(170, colors.Primary),
                LineStyle = LineStyle.Dash,
                StrokeThickness = 1,
                Layer = AnnotationLayer.AboveSeries,
                XAxisKey = HourAxisKey
            });

            return model;
        }

        public static PlotModel Build(
                ForecastSnapshot snapshot,
                DateTime fromLocal,
                DateTime toLocal,
                DateTime nowLocal,
                IReadOnlyList<DarkWindow> darkWindows,
                ForecastChartColors colors,
                IReadOnlyList<LivePoint> livePoints = null,
                ForecastThresholds thresholds = null,
                LiveSecondaryAxis liveAxis = null) {

            var model = new ForecastPlotModel {
                Background = OxyColors.Transparent,
                PlotAreaBackground = OxyColors.Transparent,
                PlotAreaBorderColor = colors.Border,
                IsLegendVisible = false,
                Padding = new OxyThickness(0),
                // Only what the tick labels need: wide enough on the left for "100%", one row of hour labels at the
                // bottom (the day ruler is inside the plot), and enough on the right that the last hour is not clipped -
                // or wide enough for the degree labels when the live overlay brings its own axis.
                PlotMargins = new OxyThickness(PercentLabelWidth, 6, NoDegreeAxisRightMargin, double.NaN)
            };

            var faint = OxyColor.FromAColor(60, colors.Primary);

            model.Axes.Add(new LinearAxis {
                Position = AxisPosition.Left,
                Minimum = YMinimum,
                Maximum = YMaximum,
                MajorStep = 25,
                MinorStep = 25,
                MinimumPadding = 0,
                MaximumPadding = 0,
                AxislineColor = colors.Primary,
                TextColor = colors.Primary,
                TicklineColor = colors.Secondary,
                MajorGridlineStyle = LineStyle.Dot,
                MajorGridlineColor = faint,
                IsPanEnabled = false,
                IsZoomEnabled = false,
                LabelFormatter = value => value > 100 || value < 0 ? string.Empty : string.Format(CultureInfo.InvariantCulture, "{0:0}%", value)
            });

            // Degrees on the left (see LayOutValueAxes), in the live line's own colour so it is obvious which line it belongs to. No
            // gridlines of its own: the percent axis already rules the plot and a second grid would only fight it.
            if (liveAxis != null) {
                model.Axes.Add(new DegreeAxis {
                    Key = LiveAxisKey,
                    Position = AxisPosition.Left,
                    Minimum = liveAxis.Minimum,
                    Maximum = liveAxis.Maximum,
                    ClearTo = liveAxis.ClearTo,
                    OvercastFrom = liveAxis.OvercastFrom,
                    MinimumPadding = 0,
                    MaximumPadding = 0,
                    AxislineColor = colors.Secondary,
                    // Transparent, not absent: the renderer still measures the labels, so the axis reserves the same
                    // room for the coloured ones drawn over them.
                    TextColor = OxyColors.Transparent,
                    TicklineColor = colors.Secondary,
                    MajorGridlineStyle = LineStyle.None,
                    MinorGridlineStyle = LineStyle.None,
                    IsPanEnabled = false,
                    IsZoomEnabled = false,
                    LabelFormatter = value => string.Format(CultureInfo.InvariantCulture, liveAxis.LabelFormat, value)
                });
                LayOutValueAxes(model, true);
            }

            // Hours on the first tier, days underneath. Explicit Minimum/Maximum, so the data spans the full width.
            // No fixed MajorStep: a hard 3-hourly step is legible on the options page and unreadable in a narrow
            // dockable, where the labels collide. Left to the axis, the step widens to whatever fits, which is what
            // the live chart has always done. HourLabelWidth is the room one "HH" needs either side of a tick, and
            // HourAxis supplies the two- and three-hourly steps OxyPlot's own ladder skips.
            model.Axes.Add(new HourAxis {
                Key = HourAxisKey,
                Position = AxisPosition.Bottom,
                Minimum = DateTimeAxis.ToDouble(fromLocal),
                Maximum = DateTimeAxis.ToDouble(toLocal),
                IntervalType = DateTimeIntervalType.Hours,
                MinimumMajorStep = 1d / 24d,
                IntervalLength = HourLabelWidth,
                StringFormat = "HH",
                MinimumPadding = 0,
                MaximumPadding = 0,
                AxislineColor = colors.Primary,
                TextColor = colors.Primary,
                TicklineColor = colors.Secondary,
                MajorGridlineStyle = LineStyle.Dot,
                MajorGridlineColor = faint,
                IsPanEnabled = false,
                IsZoomEnabled = false
            });

            // Days on the tier below the hours, out of the plot area entirely. No line or gridlines of its own: the
            // hour axis already draws the frame, and a second one under it would read as a second chart.
            //
            // Only once the chart covers a day or more. Counting the dates on screen is the wrong test: a single
            // night crosses midnight and so touches two of them, yet naming both says nothing the hours have not
            // already said, and costs a row of height to do it. With the bottom margin automatic, leaving the axis
            // out gives that height back to the plot.
            if (toLocal - fromLocal >= DayCaptionsFrom) {
                model.Axes.Add(new DayAxis {
                    Position = AxisPosition.Bottom,
                    PositionTier = 1,
                    Minimum = DateTimeAxis.ToDouble(fromLocal),
                    Maximum = DateTimeAxis.ToDouble(toLocal),
                    MinimumPadding = 0,
                    MaximumPadding = 0,
                    AxislineStyle = LineStyle.None,
                    TextColor = colors.Primary,
                    TicklineColor = colors.Secondary,
                    MajorGridlineStyle = LineStyle.None,
                    MinorGridlineStyle = LineStyle.None,
                    TickStyle = TickStyle.Outside,
                    IsPanEnabled = false,
                    IsZoomEnabled = false,
                    LabelFormatter = value => DayAxis.Name(DateTimeAxis.ToDateTime(value).Date, DayWidth(DateTimeAxis.ToDateTime(value), fromLocal, toLocal))
                });
            }

            foreach (var window in darkWindows) {
                var start = window.Start < fromLocal ? fromLocal : window.Start;
                var end = window.End > toLocal ? toLocal : window.End;
                if (end <= start) {
                    continue;
                }
                model.Annotations.Add(new RectangleAnnotation {
                    MinimumX = DateTimeAxis.ToDouble(start),
                    MaximumX = DateTimeAxis.ToDouble(end),
                    MinimumY = 0,
                    MaximumY = YMaximum,
                    Fill = colors.Night,
                    Layer = AnnotationLayer.BelowSeries,
                    XAxisKey = HourAxisKey,
                    Tag = DarkWindowTag
                });
            }

            // The past is dimmed rather than hidden, so recent hours give context for where the forecast is heading.
            if (nowLocal > fromLocal) {
                model.Annotations.Add(new RectangleAnnotation {
                    MinimumX = DateTimeAxis.ToDouble(fromLocal),
                    MaximumX = DateTimeAxis.ToDouble(nowLocal),
                    MinimumY = 0,
                    MaximumY = YMaximum,
                    Fill = OxyColor.FromAColor(30, colors.Secondary),
                    Layer = AnnotationLayer.BelowSeries,
                    XAxisKey = HourAxisKey,
                    Tag = PastTag
                });
            }

            // Contiguous clear hours, so the window a Wait instruction is looking for is visible at a glance.
            if (thresholds != null && snapshot != null && snapshot.IsValid) {
                foreach (var (start, end) in WithinNight(ClearStretches(snapshot, fromLocal, toLocal, thresholds), darkWindows)) {
                    model.Annotations.Add(new RectangleAnnotation {
                        MinimumX = DateTimeAxis.ToDouble(start),
                        MaximumX = DateTimeAxis.ToDouble(end),
                        MinimumY = 0,
                        MaximumY = YMaximum,
                        Fill = colors.ClearWindow,
                        Layer = AnnotationLayer.BelowSeries,
                        XAxisKey = HourAxisKey,
                        Tag = ClearWindowTag
                    });
                }
            }

            var cloud = new AreaSeries {
                XAxisKey = HourAxisKey,
                Color = colors.Primary,
                Fill = OxyColor.FromAColor(70, colors.Primary),
                StrokeThickness = 2,
                ConstantY2 = 0,
                TrackerFormatString = "{2:ddd HH:mm}  cloud {4:0}%"
            };
            var precipitation = new LineSeries {
                XAxisKey = HourAxisKey,
                Color = colors.Secondary,
                StrokeThickness = 2,
                LineStyle = LineStyle.Solid,
                TrackerFormatString = "{2:ddd HH:mm}  precipitation {4:0}%"
            };

            if (snapshot != null && snapshot.IsValid) {
                foreach (var hour in snapshot.Hours) {
                    var local = Clip(hour, fromLocal);
                    if (hour.EndUtc.ToLocalTime() <= fromLocal || local > toLocal) {
                        continue;
                    }
                    var x = DateTimeAxis.ToDouble(local);
                    var value = CloudValue(hour, thresholds);
                    if (value.HasValue) {
                        cloud.Points.Add(new DataPoint(x, value.Value));
                    }
                    if (hour.PrecipitationProbability.HasValue) {
                        precipitation.Points.Add(new DataPoint(x, hour.PrecipitationProbability.Value));
                    }
                }
            }

            model.Series.Add(cloud);
            model.Series.Add(precipitation);

            // What the station actually measured: the gap between this line and the filled area over the same hours is
            // the disagreement the blending rules have to resolve. In percent it shares the forecast's own axis; in
            // degrees it is drawn against the right-hand axis, whose range makes the two directly comparable anyway.
            // The thresholds are read on whichever scale the overlay is drawn against, so the colours mean the same
            // thing whether the station reports percent or degrees.
            var liveClearTo = liveAxis == null ? thresholds?.MaxCloudCover ?? double.NaN : liveAxis.ClearTo;
            var liveOvercastFrom = liveAxis == null ? thresholds?.OvercastCloudCover ?? double.NaN : liveAxis.OvercastFrom;
            AddLiveTrace(model, livePoints, fromLocal, toLocal, liveClearTo, liveOvercastFrom,
                HourAxisKey, liveAxis == null ? null : LiveAxisKey,
                liveAxis == null
                    ? "{2:ddd HH:mm}  live {4:0}%"
                    : "{2:ddd HH:mm}  live " + liveAxis.LabelFormat.Replace("{0", "{4"),
                2.5, liveAxis == null ? 0d : double.NaN);

            model.Annotations.Add(new LineAnnotation {
                Type = LineAnnotationType.Vertical,
                X = DateTimeAxis.ToDouble(nowLocal),
                Color = colors.Primary,
                LineStyle = LineStyle.Dash,
                StrokeThickness = 1,
                Text = "now",
                TextColor = colors.Primary,
                TextHorizontalAlignment = HorizontalAlignment.Right,
                TextVerticalAlignment = VerticalAlignment.Top,
                Layer = AnnotationLayer.AboveSeries,
                XAxisKey = HourAxisKey
            });

            return model;
        }
    }
}
