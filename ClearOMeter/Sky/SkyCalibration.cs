using NINA.Plugin.ClearOMeter.Settings;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace NINA.Plugin.ClearOMeter.Sky {

    // What was in the air when a reading was taken. Any part may be missing: an older record carries no sun
    // altitude, and a weather device that reports no humidity gives no dew point.
    public readonly record struct SkyContext(double SunAltitude, double DewPoint, double Ambient) {
        public static readonly SkyContext Unknown = new SkyContext(double.NaN, double.NaN, double.NaN);

        public static SkyContext From(SkyHistoryRecord record) =>
            new SkyContext(record.SunAltitude, SkyCalibration.DewPoint(record.Ambient, record.Humidity), record.Ambient);
    }

    // The reading drifts colder as the sun climbs - by about 6 degC at midsummer noon - and the drift is not the
    // same for a clear sky as for an overcast one, so it cannot be taken out with a single offset. Each part of the
    // day is therefore fitted separately.
    public enum SunBand {
        Night,
        Twilight,
        LowSun,
        HighSun
    }

    public interface ISkyPercentMapping {

        double ToPercent(double skyTemperature);

        double ToPercent(double skyTemperature, SkyContext context);

        (double ClearTo, double OvercastFrom) Boundaries(SkyContext context);

        double Excess(double skyTemperature, SkyContext context);

        string Description { get; }
    }

    public sealed class ManualSkyMapping : ISkyPercentMapping {

        public ManualSkyMapping(double clearAt, double overcastAt) {
            ClearAt = clearAt;
            OvercastAt = overcastAt;
        }

        public double ClearAt { get; }
        public double OvercastAt { get; }

        public double ToPercent(double skyTemperature) {
            if (double.IsNaN(skyTemperature) || OvercastAt <= ClearAt) {
                return double.NaN;
            }
            return Math.Clamp(100d * (skyTemperature - ClearAt) / (OvercastAt - ClearAt), 0d, 100d);
        }

        // Thresholds the user typed are the thresholds the user meant, whatever the sun and the air are doing.
        public double ToPercent(double skyTemperature, SkyContext context) => ToPercent(skyTemperature);

        public (double ClearTo, double OvercastFrom) Boundaries(SkyContext context) =>
            OvercastAt <= ClearAt ? (double.NaN, double.NaN) : (ClearAt, OvercastAt);

        public double Excess(double skyTemperature, SkyContext context) => double.NaN;

        public string Description => string.Format(CultureInfo.InvariantCulture, "Manual: clear at {0:0.0}°, overcast at {1:0.0}°", ClearAt, OvercastAt);
    }

    // What a clear sky reads in given air: a plane in dew point and air temperature. Level is the answer when
    // neither is known - the plain median of the class, which is what this was before the air came into it.
    public sealed record BaselineFit(double Intercept, double DewPointSlope, double AmbientSlope, double Level) {

        public BaselineFit(double level) : this(level, 0d, 0d, level) {
        }

        public double Baseline(double dewPoint, double ambient) =>
            double.IsNaN(dewPoint) || double.IsNaN(ambient)
                ? Level
                : Intercept + DewPointSlope * dewPoint + AmbientSlope * ambient;

        public double Baseline(SkyContext context) => Baseline(context.DewPoint, context.Ambient);

        public double Baseline() => Level;
    }

    // One part of the day. Overcast is held as a distance above the clear baseline rather than as a baseline of
    // its own: the two move together with the air, and the gap between them is what a percentage is measured on.
    //
    // OvercastLevel is the same class as a plain median, for readings that arrive with no air to go on. It has to
    // be carried separately: the excess is measured against a baseline that moves, so pairing it with the plain
    // level would put an overcast reading at 93% of the way to overcast instead of 100%.
    public sealed record BandFit(BaselineFit Clear, double OvercastExcess, double OvercastLevel,
                                 int ClearSamples, int OvercastSamples) {

        public double Span(bool haveAir) => haveAir ? OvercastExcess : OvercastLevel - Clear.Level;
    }

    public sealed record SkyCalibrationResult : ISkyPercentMapping {
        public const int MinSamplesForSlope = 20;

        public bool IsValid { get; init; }
        public int ClearSamples { get; init; }
        public int OvercastSamples { get; init; }
        public double ClearIntercept { get; init; } = double.NaN;
        public double OvercastIntercept { get; init; } = double.NaN;

        // One baseline per part of the day. Null, or missing a band, falls back to the pooled pair and then to
        // the two intercepts above, so a result built by hand still maps.
        public IReadOnlyDictionary<SunBand, BandFit> Bands { get; init; }

        public string Status { get; init; }

        public double ClearBaseline() => ClearIntercept;

        public double OvercastBaseline() => OvercastIntercept;

        public BandFit FitFor(SunBand band) {
            if (Bands == null) {
                return null;
            }
            if (Bands.TryGetValue(band, out var fit)) {
                return fit;
            }
            return Bands.TryGetValue(SunBand.Night, out var pooled) ? pooled : null;
        }

        public double ClearBaseline(SkyContext context) {
            var fit = FitFor(SkyCalibration.BandFor(context.SunAltitude));
            return fit == null ? ClearIntercept : fit.Clear.Baseline(context);
        }

        public double OvercastBaseline(SkyContext context) {
            var fit = FitFor(SkyCalibration.BandFor(context.SunAltitude));
            return fit == null ? OvercastIntercept : fit.Clear.Baseline(context) + fit.Span(HaveAir(context));
        }

        private static bool HaveAir(SkyContext context) =>
            !double.IsNaN(context.DewPoint) && !double.IsNaN(context.Ambient);

        // How far above a clear sky this reading sits, in degrees. Zero means "reads exactly like a clear sky in
        // this air, under this sun", which is the one statement that means the same thing in January and in July.
        public double Excess(double skyTemperature, SkyContext context) {
            if (!IsValid || double.IsNaN(skyTemperature)) {
                return double.NaN;
            }
            var clear = ClearBaseline(context);
            return double.IsNaN(clear) ? double.NaN : skyTemperature - clear;
        }

        public double ToPercent(double skyTemperature) => ToPercent(skyTemperature, SkyContext.Unknown);

        public double ToPercent(double skyTemperature, SkyContext context) {
            var excess = Excess(skyTemperature, context);
            if (double.IsNaN(excess)) {
                return double.NaN;
            }
            var fit = FitFor(SkyCalibration.BandFor(context.SunAltitude));
            var span = fit != null ? fit.Span(HaveAir(context)) : OvercastIntercept - ClearIntercept;
            if (double.IsNaN(span) || span < SkyCalibration.MinSeparation) {
                return double.NaN;
            }
            return Math.Clamp(100d * excess / span, 0d, 100d);
        }

        public (double ClearTo, double OvercastFrom) Boundaries(SkyContext context) {
            var clear = IsValid ? ClearBaseline(context) : double.NaN;
            var fit = FitFor(SkyCalibration.BandFor(context.SunAltitude));
            var span = fit != null ? fit.Span(HaveAir(context)) : OvercastIntercept - ClearIntercept;
            if (double.IsNaN(clear) || double.IsNaN(span) || span < SkyCalibration.MinSeparation) {
                return (double.NaN, double.NaN);
            }
            return (clear + SkyCalibration.ClearExcess,
                    clear + Math.Max(SkyCalibration.MinOvercastExcess, SkyCalibration.OvercastSpanShare * span));
        }

        public string Description => IsValid
            ? string.Format(CultureInfo.InvariantCulture, "Calibrated: clear at {0:0.0}°C, overcast at {1:0.0}°C ({2} clear / {3} overcast hours)",
                ClearIntercept, OvercastIntercept, ClearSamples, OvercastSamples)
            : Status;
    }

    // Learns what a CLEAR sky reads, and judges every reading by how far above that it sits.
    //
    // The sensor does not measure cloud. It measures how much longwave the sky sends down, and that is set by the
    // water in the air and the temperature of it as much as by cloud, so the reading a clear sky gives moves by
    // tens of degrees around the year - near -25 degC on a dry winter night, -12 on a damp summer one - and
    // several degrees more with the sun on the housing. Over three years of recorded hours the scatter of
    // readings against cloud cover is some 30 degC thick, and no threshold laid across it holds in every season.
    // Almost none of that is the sensor: on consecutive clear hours it repeats to 0.7 degC.
    //
    // So the two anchor classes are used differently. The clear hours fit a baseline - what a clear sky reads in
    // this air, under this sun - and the overcast hours fit how far above it an overcast sky sits. A reading
    // becomes its excess above the clear baseline, which lands near zero for a clear sky in any month, and the
    // percentage is how far that excess has travelled towards the overcast one.
    //
    // On the recorded years one rule then holds across the whole record where a threshold in degrees cannot: 91%
    // of confident hours placed correctly against 84%, steady from winter to summer and from midnight to noon
    // instead of sagging ten points in summer daylight. What it does not repair is Open-Meteo calling a fogged-in
    // January night clear - confirmed against the all-sky camera - which is most of what is left.
    public static class SkyCalibration {
        public const int MinAnchorSamples = 5;
        public const int MinBandAnchorSamples = 12;
        public const double MinDewPointSpanForSlope = 5d;
        public const double MaxDewPointSlope = 1.5d;
        public const double MinSeparation = 3d;
        public const int MaxSamplesPerAnchor = 500;

        public const double ClearExcess = 4.5d;
        public const double MinOvercastExcess = 8d;
        public const double OvercastSpanShare = 0.5d;

        // An hour the model called clear but that was fogged in reads warm, sometimes by twenty degrees. Those
        // hours are in the clear anchors and a least-squares fit has no defence against them - on this record
        // they drag the January baseline two degrees warm, so a genuinely clear winter night then reads below
        // its own baseline. The contamination only ever goes one way, a mislabelled clear hour being warmer and
        // never colder, so the fit is trimmed on that side alone: fit, drop the anchors sitting more than this
        // far above it, fit again.
        public const double WarmOutlierTrim = 4d;
        public const int TrimPasses = 2;

        // The sensor's state drifts over years - a failing supply cost this one several degrees of signal before
        // it was repaired - so the baseline is fitted on recent hours rather than on everything ever recorded.
        // Long enough to span a spell of weather and to hold enough clear hours in a poor month; short enough
        // that a change in the season, or in the sensor, is followed rather than averaged away.
        public static readonly TimeSpan AnchorWindow = TimeSpan.FromDays(45);

        // Where the sun stops being a night sky and starts warming the sensor. -6 is the same horizon the recorder
        // uses for a dark hour; 0 and 20 are where the measured drift steps up.
        public const double TwilightAltitude = -6d;
        public const double DaylightAltitude = 0d;
        public const double HighSunAltitude = 20d;

        public static SunBand BandFor(double sunAltitude) {
            if (double.IsNaN(sunAltitude) || sunAltitude < TwilightAltitude) {
                return SunBand.Night;
            }
            if (sunAltitude < DaylightAltitude) {
                return SunBand.Twilight;
            }
            return sunAltitude < HighSunAltitude ? SunBand.LowSun : SunBand.HighSun;
        }

        // Magnus. The dew point is what the baseline leans on rather than humidity on its own: humidity says how
        // close the air is to saturation, the dew point says how much water is actually in it, and it is the water
        // that radiates back.
        public static double DewPoint(double ambient, double humidity) {
            if (double.IsNaN(ambient) || double.IsNaN(humidity) || humidity <= 0d || humidity > 100d) {
                return double.NaN;
            }
            const double a = 17.27d, b = 237.7d;
            var gamma = a * ambient / (b + ambient) + Math.Log(humidity / 100d);
            return b * gamma / (a - gamma);
        }

        public static SkyCalibrationResult Fit(IEnumerable<SkyHistoryRecord> records, double clearThreshold, double overcastThreshold) =>
            Fit(records, clearThreshold, overcastThreshold, true, true);

        public static SkyCalibrationResult Fit(IEnumerable<SkyHistoryRecord> records, double clearThreshold, double overcastThreshold,
                                               bool perSunBand, bool followAir) {
            var usable = records
                .Where(r => r.ModelCloudCover.HasValue && !double.IsNaN(r.Sky))
                .OrderByDescending(r => r.HourStartUtc)
                .ToList();

            var allClear = usable.Where(r => r.ModelCloudCover.Value <= clearThreshold).ToList();
            var allOvercast = usable.Where(r => r.ModelCloudCover.Value >= overcastThreshold).ToList();

            // Recent hours only. If the window is too thin to fit on - a run of overcast weeks, or a history that
            // has only just begun - reach further back rather than refuse to answer.
            if (usable.Count > 0) {
                var cutoff = usable[0].HourStartUtc - AnchorWindow;
                var recentClear = allClear.Where(r => r.HourStartUtc >= cutoff).ToList();
                var recentOvercast = allOvercast.Where(r => r.HourStartUtc >= cutoff).ToList();
                if (recentClear.Count >= SkyCalibrationResult.MinSamplesForSlope && recentOvercast.Count >= SkyCalibrationResult.MinSamplesForSlope) {
                    allClear = recentClear;
                    allOvercast = recentOvercast;
                }
            }

            var clear = allClear.Take(MaxSamplesPerAnchor).ToList();
            var overcast = allOvercast.Take(MaxSamplesPerAnchor).ToList();

            if (clear.Count < MinAnchorSamples || overcast.Count < MinAnchorSamples) {
                return new SkyCalibrationResult {
                    IsValid = false,
                    ClearSamples = clear.Count,
                    OvercastSamples = overcast.Count,
                    Status = $"Uncalibrated ({clear.Count}/{MinAnchorSamples} clear, {overcast.Count}/{MinAnchorSamples} overcast hours)"
                };
            }

            var bands = FitBands(clear, overcast, allClear, allOvercast, perSunBand, followAir);

            // The headline pair is what the settings panel prints and what the chart draws its two lines at: the
            // level of each class over the window, before any air is taken into account.
            var result = new SkyCalibrationResult {
                IsValid = true,
                ClearSamples = clear.Count,
                OvercastSamples = overcast.Count,
                ClearIntercept = Median(clear.Select(r => r.Sky).ToList()),
                OvercastIntercept = Median(overcast.Select(r => r.Sky).ToList()),
                Bands = bands,
                Status = "Calibrated"
            };

            // The two must stay apart to mean anything: a reading is read as how far it has travelled between
            // them, and a gap this small describes the scatter of the sensor rather than the state of the sky.
            var separation = bands[SunBand.Night].OvercastExcess;
            if (separation < MinSeparation) {
                return result with {
                    IsValid = false,
                    Status = string.Format(CultureInfo.InvariantCulture,
                        "Inconsistent calibration: overcast and clear baselines only {0:0.0}° apart, less than the {1:0}° needed",
                        separation, MinSeparation)
                };
            }

            return result;
        }

        private static IReadOnlyDictionary<SunBand, BandFit> FitBands(IReadOnlyList<SkyHistoryRecord> clear,
                                                                      IReadOnlyList<SkyHistoryRecord> overcast,
                                                                      IReadOnlyList<SkyHistoryRecord> allClear,
                                                                      IReadOnlyList<SkyHistoryRecord> allOvercast,
                                                                      bool perSunBand, bool followAir) {
            var bands = new Dictionary<SunBand, BandFit> {
                [SunBand.Night] = Band(clear, overcast, followAir)
            };
            if (!perSunBand) {
                return bands;
            }

            // Each part of the day the record covers properly gets its own pair; the rest share the pooled one.
            // The cap on anchors is applied per band, not once over the whole record - taking the most recent
            // hours first and splitting them afterwards starves whichever band the season is currently short of.
            foreach (var band in Enum.GetValues<SunBand>()) {
                var bandClear = allClear.Where(r => BandFor(r.SunAltitude) == band).Take(MaxSamplesPerAnchor).ToList();
                var bandOvercast = allOvercast.Where(r => BandFor(r.SunAltitude) == band).Take(MaxSamplesPerAnchor).ToList();
                if (bandClear.Count < MinBandAnchorSamples || bandOvercast.Count < MinBandAnchorSamples) {
                    continue;
                }
                bands[band] = Band(bandClear, bandOvercast, followAir);
            }
            return bands;
        }

        private static BandFit Band(IReadOnlyList<SkyHistoryRecord> clear, IReadOnlyList<SkyHistoryRecord> overcast, bool followAir) {
            var baseline = FitBaselineFor(clear, followAir);

            // How far above the clear baseline an overcast sky sits, measured hour by hour against the baseline
            // as it stood in that hour's own air, so the gap is not smeared by the seasons the anchors span.
            var excesses = overcast.Select(r => r.Sky - baseline.Baseline(SkyContext.From(r))).ToList();
            return new BandFit(baseline, Median(excesses), Median(overcast.Select(r => r.Sky).ToList()),
                               clear.Count, overcast.Count);
        }

        public static BaselineFit FitBaselineFor(IReadOnlyList<SkyHistoryRecord> anchors) => FitBaselineFor(anchors, false);

        // A clear sky reads warmer under damp air - about 0.6 degC per degree of dew point on this station - and
        // warmer again as the air itself warms. A flat baseline carries that whole swing as error, which is why a
        // reading of -15 means one thing in July and another in January.
        //
        // Air temperature sits in here alongside the dew point despite being what the sensor's own K factors are
        // meant to correct for. Measured, the pair beats the dew point alone, because the K factors are tuned
        // once for a sensor while this follows whatever they leave behind - including the sun on the housing,
        // which is systematic within a part of the day and so cancels between baseline and reading.
        public static BaselineFit FitBaselineFor(IReadOnlyList<SkyHistoryRecord> anchors, bool followAir) {
            var level = Median(anchors.Select(r => r.Sky).ToList());
            if (!followAir) {
                return new BaselineFit(level);
            }

            var points = anchors
                .Select(r => (Context: SkyContext.From(r), r.Sky))
                .Where(p => !double.IsNaN(p.Context.DewPoint) && !double.IsNaN(p.Context.Ambient))
                .ToList();
            if (points.Count < SkyCalibrationResult.MinSamplesForSlope) {
                return new BaselineFit(level);
            }
            var span = points.Max(p => p.Context.DewPoint) - points.Min(p => p.Context.DewPoint);
            if (span < MinDewPointSpanForSlope) {
                return new BaselineFit(level);
            }

            var solved = LeastSquares(points);
            if (solved == null) {
                return new BaselineFit(level);
            }

            for (var pass = 0; pass < TrimPasses; pass++) {
                var kept = points
                    .Where(p => p.Sky - (solved[0] + solved[1] * p.Context.DewPoint + solved[2] * p.Context.Ambient) <= WarmOutlierTrim)
                    .ToList();
                if (kept.Count < SkyCalibrationResult.MinSamplesForSlope || kept.Count == points.Count) {
                    break;
                }
                var refit = LeastSquares(kept);
                if (refit == null) {
                    break;
                }
                points = kept;
                solved = refit;
            }

            // Damper air can only push the reading up. A negative slope there would be the anchors disagreeing
            // with their labels rather than the sky, and left alone it would let the baselines cross.
            var dewSlope = Math.Clamp(solved[1], 0d, MaxDewPointSlope);
            var airSlope = Math.Clamp(solved[2], -MaxDewPointSlope, MaxDewPointSlope);
            return new BaselineFit(solved[0], dewSlope, airSlope, level);
        }

        // sky = a + b*dewPoint + c*ambient, by normal equations and Gaussian elimination.
        private static double[] LeastSquares(IReadOnlyList<(SkyContext Context, double Sky)> points) {
            const int n = 3;
            var a = new double[n, n];
            var b = new double[n];
            foreach (var (context, sky) in points) {
                var x = new[] { 1d, context.DewPoint, context.Ambient };
                for (var i = 0; i < n; i++) {
                    b[i] += x[i] * sky;
                    for (var j = 0; j < n; j++) {
                        a[i, j] += x[i] * x[j];
                    }
                }
            }
            for (var i = 0; i < n; i++) {
                if (Math.Abs(a[i, i]) < 1e-9) {
                    return null;
                }
                for (var j = i + 1; j < n; j++) {
                    var factor = a[j, i] / a[i, i];
                    for (var k = 0; k < n; k++) {
                        a[j, k] -= factor * a[i, k];
                    }
                    b[j] -= factor * b[i];
                }
            }
            var coefficients = new double[n];
            for (var i = n - 1; i >= 0; i--) {
                var sum = b[i];
                for (var j = i + 1; j < n; j++) {
                    sum -= a[i, j] * coefficients[j];
                }
                coefficients[i] = sum / a[i, i];
            }
            return coefficients.Any(double.IsNaN) ? null : coefficients;
        }

        public static double Median(IReadOnlyList<double> values) {
            if (values.Count == 0) {
                return double.NaN;
            }
            var sorted = values.OrderBy(v => v).ToList();
            var mid = sorted.Count / 2;
            return sorted.Count % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2d;
        }
    }
}
