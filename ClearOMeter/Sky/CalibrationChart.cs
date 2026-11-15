using NINA.Plugin.ClearOMeter.Forecast;
using NINA.Plugin.ClearOMeter.Settings;
using OxyPlot;
using OxyPlot.Annotations;
using OxyPlot.Axes;
using OxyPlot.Series;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace NINA.Plugin.ClearOMeter.Sky {

    // Every recorded hour as one point: what the model said the cloud cover was, against what the sensor read.
    //
    // The height of a point is the reading, uncalibrated, exactly as it was recorded. Changing the cloud metric
    // changes which hours count as clear, where each point sits left to right and what colour it is - it must
    // never change the height, because the height is a measurement. Drawing the points against the calibration
    // baseline was tried and reverted: it made every hour move when the combo changed, which is nonsense.
    public static class CalibrationChart {
        public const string ClearAnchorsTag = "clear-anchors";
        public const string OvercastAnchorsTag = "overcast-anchors";
        public const string MiddlingTag = "middling";
        public const string ClearBaselineTag = "clear-baseline";
        public const string OvercastBaselineTag = "overcast-baseline";

        public static readonly OxyColor ClearPoint = OxyColor.FromRgb(0x4C, 0xAF, 0x50);
        public static readonly OxyColor OvercastPoint = OxyColor.FromRgb(0xF4, 0x43, 0x36);

        public static PlotModel Build(IEnumerable<SkyHistoryRecord> records, CloudCoverMetric metric,
                double clearThreshold, double overcastThreshold, SkyCalibrationResult calibration,
                ForecastChartColors colors) {
            var model = Frame(colors, value => string.Format(CultureInfo.InvariantCulture, "{0:0} °C", value));

            var labelled = records
                .Select(r => r.WithMetric(metric))
                .Where(r => r.ModelCloudCover.HasValue && !double.IsNaN(r.Sky))
                .ToList();

            var calibrated = calibration != null && calibration.IsValid;
            var marker = MarkerFor(labelled.Count);

            // The hours the model was unsure about are drawn too, faintly: they teach the fit nothing, but they are
            // most of the sky between the two classes and show how cleanly the sensor tracks it.
            Add(model, MiddlingTag, OxyColor.FromAColor(90, colors.Secondary), marker with { Size = marker.Size * 0.85 },
                labelled.Where(r => r.ModelCloudCover.Value > clearThreshold && r.ModelCloudCover.Value < overcastThreshold));
            Add(model, ClearAnchorsTag, ClearPoint, marker,
                labelled.Where(r => r.ModelCloudCover.Value <= clearThreshold));
            Add(model, OvercastAnchorsTag, OvercastPoint, marker,
                labelled.Where(r => r.ModelCloudCover.Value >= overcastThreshold));

            // The fit itself: the two levels a reading is read as falling between, in the same degrees as the
            // points. These do follow the metric, because they are what the metric's own anchors read.
            if (calibrated) {
                Line(model, ClearBaselineTag, calibration.ClearBaseline(), ClearPoint, "clear");
                Line(model, OvercastBaselineTag, calibration.OvercastBaseline(), OvercastPoint, "overcast");
            }

            return model;
        }

        // Axes, margins and colours, shared by both panels so they line up under one another.
        private static PlotModel Frame(ForecastChartColors colors, Func<double, string> degrees) {
            var model = new PlotModel {
                Background = OxyColors.Transparent,
                PlotAreaBackground = OxyColors.Transparent,
                PlotAreaBorderColor = colors.Border,
                IsLegendVisible = false,
                Padding = new OxyThickness(0),
                PlotMargins = new OxyThickness(46, 6, 10, 26)
            };
            var faint = OxyColor.FromAColor(60, colors.Primary);
            model.Axes.Add(new LinearAxis {
                Position = AxisPosition.Bottom,
                Minimum = -2,
                Maximum = 102,
                MajorStep = 25,
                MinorStep = 25,
                AxislineColor = colors.Primary,
                TextColor = colors.Primary,
                TicklineColor = colors.Secondary,
                MajorGridlineStyle = LineStyle.Dot,
                MajorGridlineColor = faint,
                IsPanEnabled = false,
                IsZoomEnabled = false,
                LabelFormatter = value => string.Format(CultureInfo.InvariantCulture, "{0:0}%", value)
            });
            model.Axes.Add(new LinearAxis {
                Position = AxisPosition.Left,
                AxislineColor = colors.Primary,
                TextColor = colors.Primary,
                TicklineColor = colors.Secondary,
                MajorGridlineStyle = LineStyle.Dot,
                MajorGridlineColor = faint,
                IsPanEnabled = false,
                IsZoomEnabled = false,
                LabelFormatter = degrees
            });
            return model;
        }

        // The anchors the excess panel always measures against, whichever metric is being displayed. It has to be
        // fixed: fitting it on the selected metric made every point jump when the combo changed, which is the one
        // thing a measurement must never do. These are the weights the sensor was measured to respond to.
        public const CloudCoverMetric BaselineMetric = CloudCoverMetric.LowHalfMidTenthHigh;

        // The same hours, drawn as degrees above what a clear sky reads in the air of that hour.
        //
        // The raw panel is honest but unreadable: a clear sky reads near -25 on a dry winter night and -12 on a
        // damp summer one, so three years of hours make a band some 30 degC thick whatever the sky was doing.
        // Against its own baseline a clear hour sits on zero in any season, at any sun altitude, in any state the
        // sensor has been in - which is what makes the two classes visibly separate rather than smeared.
        //
        // Every point keeps the baseline of its own month. One fit describes the last few weeks, and judging a
        // 2024 hour by it would put the sensor's drift and half a year of season back into the picture.
        public static PlotModel BuildExcess(IEnumerable<SkyHistoryRecord> records, CloudCoverMetric metric,
                double clearThreshold, double overcastThreshold, SkyCalibrationResult calibration,
                ForecastChartColors colors) {
            var model = Frame(colors, value => string.Format(CultureInfo.InvariantCulture, "{0:+0;-0;0} °C", value));
            var all = records.ToList();
            var labelled = all
                .Select(r => r.WithMetric(metric))
                .Where(r => r.ModelCloudCover.HasValue && !double.IsNaN(r.Sky))
                .ToList();
            if (calibration == null || !calibration.IsValid || labelled.Count == 0) {
                return model;
            }

            var anchors = all
                .Select(r => r.WithMetric(BaselineMetric))
                .Where(r => r.ModelCloudCover.HasValue && !double.IsNaN(r.Sky))
                .ToList();
            var local = LocalFits(anchors, clearThreshold, overcastThreshold, calibration);
            var marker = MarkerFor(labelled.Count);

            AddExcess(model, MiddlingTag, OxyColor.FromAColor(90, colors.Secondary), marker with { Size = marker.Size * 0.85 },
                labelled.Where(r => r.ModelCloudCover.Value > clearThreshold && r.ModelCloudCover.Value < overcastThreshold), local);
            AddExcess(model, ClearAnchorsTag, ClearPoint, marker,
                labelled.Where(r => r.ModelCloudCover.Value <= clearThreshold), local);
            AddExcess(model, OvercastAnchorsTag, OvercastPoint, marker,
                labelled.Where(r => r.ModelCloudCover.Value >= overcastThreshold), local);

            // Clear is zero by construction - that is what the baseline is. Overcast is where the hours THIS
            // metric calls overcast actually landed, read off the points that were drawn, so the line answers the
            // combo while the points stay put.
            Line(model, ClearBaselineTag, 0d, ClearPoint, "clear");
            var overcastPoints = Series(model, OvercastAnchorsTag);
            if (overcastPoints != null && overcastPoints.Points.Count > 0) {
                Line(model, OvercastBaselineTag,
                    SkyCalibration.Median(overcastPoints.Points.Select(pt => pt.Y).ToList()), OvercastPoint, "overcast");
            }
            return model;
        }

        // What the calibration would have said at the time, one fit per month of the record.
        public static IReadOnlyDictionary<DateTime, SkyCalibrationResult> LocalFits(
                IReadOnlyList<SkyHistoryRecord> anchors, double clearThreshold, double overcastThreshold,
                SkyCalibrationResult current) {
            var fits = new Dictionary<DateTime, SkyCalibrationResult>();
            if (anchors.Count == 0) {
                return fits;
            }
            var ordered = anchors.OrderBy(r => r.HourStartUtc).ToList();
            var newestMonth = MonthOf(ordered[^1].HourStartUtc);
            foreach (var month in ordered.Select(r => MonthOf(r.HourStartUtc)).Distinct()) {
                if (month >= newestMonth) {
                    fits[month] = current;
                    continue;
                }
                var upTo = month.AddMonths(1);
                var slice = ordered
                    .Where(r => r.HourStartUtc < upTo && r.HourStartUtc >= upTo - SkyCalibration.AnchorWindow - TimeSpan.FromDays(30))
                    .ToList();
                var fit = SkyCalibration.Fit(slice, clearThreshold, overcastThreshold);
                fits[month] = fit.IsValid ? fit : current;
            }
            return fits;
        }

        public static DateTime MonthOf(DateTime utc) => new DateTime(utc.Year, utc.Month, 1, 0, 0, 0, DateTimeKind.Utc);

        private static void AddExcess(PlotModel model, string tag, OxyColor colour, Marker marker,
                IEnumerable<SkyHistoryRecord> records, IReadOnlyDictionary<DateTime, SkyCalibrationResult> local) {
            var filled = marker.Type == MarkerType.Circle;
            var ink = marker.Alpha == 255 ? colour : OxyColor.FromAColor(marker.Alpha, colour);
            var series = new ScatterSeries {
                Tag = tag,
                MarkerType = marker.Type,
                MarkerSize = marker.Size,
                MarkerFill = filled ? ink : OxyColors.Transparent,
                MarkerStroke = filled ? OxyColors.Transparent : ink,
                MarkerStrokeThickness = marker.Stroke,
                TrackerFormatString = "{4:+0.0;-0.0} °C above clear at {2:0}% forecast cloud"
            };
            foreach (var record in records) {
                if (!local.TryGetValue(MonthOf(record.HourStartUtc), out var fit)) {
                    continue;
                }
                var y = fit.Excess(record.Sky, SkyContext.From(record));
                if (double.IsNaN(y)) {
                    continue;
                }
                series.Points.Add(new ScatterPoint(record.ModelCloudCover.Value, y));
            }
            model.Series.Add(series);
        }

        public sealed record Marker(MarkerType Type, double Size, double Stroke, byte Alpha = 255);

        // A few hours are dots. A few thousand are crosses: filled dots at that count merge into one blot, where
        // open strokes still show where the hours are thickest, which is the whole point of the picture. The counts
        // are where each stops reading well at the size the panel is drawn.
        public const int DotsUpTo = 400;
        public const int PlusUpTo = 3000;

        public static Marker MarkerFor(int points) {
            if (points <= DotsUpTo) {
                return new Marker(MarkerType.Circle, 3, 0);
            }
            if (points <= PlusUpTo) {
                return new Marker(MarkerType.Plus, 2.6, 1);
            }
            // Thousands of hours cover the panel whatever shape they are drawn in, so at this count the marks are
            // also let through: where the hours pile up the colour builds, and the shape of the cloud shows.
            return new Marker(MarkerType.Cross, 1.8, 0.6, 90);
        }

        private static void Add(PlotModel model, string tag, OxyColor colour, Marker marker,
                IEnumerable<SkyHistoryRecord> records) {
            var filled = marker.Type == MarkerType.Circle;
            var ink = marker.Alpha == 255 ? colour : OxyColor.FromAColor(marker.Alpha, colour);
            var series = new ScatterSeries {
                Tag = tag,
                MarkerType = marker.Type,
                MarkerSize = marker.Size,
                MarkerFill = filled ? ink : OxyColors.Transparent,
                MarkerStroke = filled ? OxyColors.Transparent : ink,
                MarkerStrokeThickness = marker.Stroke,
                TrackerFormatString = "{4:0.0} °C at {2:0}% forecast cloud"
            };
            foreach (var record in records) {
                series.Points.Add(new ScatterPoint(record.ModelCloudCover.Value, record.Sky));
            }
            model.Series.Add(series);
        }

        private static ScatterSeries Series(PlotModel model, string tag) {
            return model.Series.OfType<ScatterSeries>().FirstOrDefault(s => (string)s.Tag == tag);
        }

        private static void Line(PlotModel model, string tag, double sky, OxyColor colour, string text) {
            if (double.IsNaN(sky)) {
                return;
            }
            model.Annotations.Add(new LineAnnotation {
                Tag = tag,
                Type = LineAnnotationType.Horizontal,
                Y = sky,
                Color = colour,
                LineStyle = LineStyle.Dash,
                StrokeThickness = 1.5,
                Text = text,
                TextColor = colour,
                TextHorizontalAlignment = OxyPlot.HorizontalAlignment.Left,
                TextVerticalAlignment = OxyPlot.VerticalAlignment.Bottom,
                TextMargin = 4,
                FontSize = 11
            });
        }
    }
}
