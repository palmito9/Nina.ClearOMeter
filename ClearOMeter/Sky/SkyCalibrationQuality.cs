using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace NINA.Plugin.ClearOMeter.Sky {

    public enum CalibrationVerdict {
        NotEnoughData,
        Poor,
        Fair,
        Good
    }

    public sealed class SkyCalibrationQuality {
        public CalibrationVerdict Verdict { get; init; }
        public int TestedHours { get; init; }
        public int CorrectHours { get; init; }
        public double Accuracy => TestedHours == 0 ? double.NaN : (double)CorrectHours / TestedHours;
        public double ClearSpread { get; init; } = double.NaN;
        public double OvercastSpread { get; init; } = double.NaN;
        public double Separation { get; init; } = double.NaN;
        public double SeparationToNoise { get; init; } = double.NaN;

        // Headline is the one scannable word; Detail carries the numbers behind it.
        public string Headline { get; init; }
        public string Detail { get; init; }
        public string Summary => $"{Headline}: {Detail}";
    }

    // Answers "is the calibration actually any good?" rather than just "did it fit?".
    //
    // The check is a chronological hold-out: the fit is recomputed on the older part of the history and then used to
    // classify the newer part, which the fit has never seen. Scoring the fit on its own training data would flatter it.
    // Only hours the model was confident about are scored, the same anchors the fit uses.
    //
    // Two numbers decide the verdict:
    //   Accuracy         - share of held-out hours the mapping puts on the right side of the clear/overcast thresholds.
    //   Separation/noise - how far apart the two baselines sit compared with the scatter of readings around them.
    //                      A large gap with tight scatter classifies reliably; a small gap buried in noise does not.
    public static class SkyCalibrationQualityCheck {
        public const double TrainingShare = 0.7;
        public const int MinTestAnchors = 10;

        // Deliberately higher than the minimum the fit itself needs. Producing a mapping from five anchors of each
        // class is reasonable - the separation test guards it - but calling that mapping good is not, so the two
        // questions get two bars: can it fit, and is it worth trusting yet.
        public const int MinAnchorsToJudge = 20;
        public const double GoodAccuracy = 0.85;
        public const double FairAccuracy = 0.70;
        public const double GoodSeparationToNoise = 4d;
        public const double FairSeparationToNoise = 2.5d;

        public static SkyCalibrationQuality Evaluate(IReadOnlyList<SkyHistoryRecord> records, double clearMaxPercent, double overcastMinPercent) {
            var labelled = records
                .Where(r => r.ModelCloudCover.HasValue && !double.IsNaN(r.Sky))
                .OrderBy(r => r.HourStartUtc)
                .ToList();

            var split = (int)(labelled.Count * TrainingShare);
            var training = labelled.Take(split).ToList();
            var test = labelled.Skip(split)
                .Where(r => r.ModelCloudCover.Value <= clearMaxPercent || r.ModelCloudCover.Value >= overcastMinPercent)
                .ToList();

            var fit = SkyCalibration.Fit(training, clearMaxPercent, overcastMinPercent);

            // Too little to judge: either the training part cannot be fitted yet, or too few recent hours to test on.
            if (test.Count < MinTestAnchors
                || fit.ClearSamples < MinAnchorsToJudge
                || fit.OvercastSamples < MinAnchorsToJudge) {
                return new SkyCalibrationQuality {
                    Verdict = CalibrationVerdict.NotEnoughData,
                    TestedHours = test.Count,
                    Headline = "Not enough history to check yet",
                    Detail = $"{fit.ClearSamples}/{MinAnchorsToJudge} clear and "
                        + $"{fit.OvercastSamples}/{MinAnchorsToJudge} overcast hours to judge on, "
                        + $"{test.Count}/{MinTestAnchors} recent confident hours to test against"
                };
            }

            // Enough history, but no usable fit: the readings do not separate clear from overcast hours at all.
            // That is a real verdict on the sensor, not missing data, so do not report it as "not enough yet".
            if (!fit.IsValid) {
                return new SkyCalibrationQuality {
                    Verdict = CalibrationVerdict.Poor,
                    TestedHours = test.Count,
                    Headline = "Poor",
                    Detail = $"the recorded readings do not separate clear from overcast hours ({fit.Status}). The manual thresholds stay in use."
                };
            }

            var correct = 0;
            foreach (var record in test) {
                var percent = fit.ToPercent(record.Sky, SkyContext.From(record));
                if (double.IsNaN(percent)) {
                    continue;
                }
                var modelSaysClear = record.ModelCloudCover.Value <= clearMaxPercent;
                var mappedClear = percent <= clearMaxPercent;
                var mappedOvercast = percent >= overcastMinPercent;
                if ((modelSaysClear && mappedClear) || (!modelSaysClear && mappedOvercast)) {
                    correct++;
                }
            }

            var clearSpread = Spread(training.Where(r => r.ModelCloudCover.Value <= clearMaxPercent), fit.ClearBaseline);
            var overcastSpread = Spread(training.Where(r => r.ModelCloudCover.Value >= overcastMinPercent), fit.OvercastBaseline);
            var separation = fit.OvercastBaseline() - fit.ClearBaseline();
            var noise = Math.Max(Math.Max(clearSpread, overcastSpread), 0.1);
            var ratio = separation / noise;

            var accuracy = (double)correct / test.Count;
            var verdict = accuracy >= GoodAccuracy && ratio >= GoodSeparationToNoise ? CalibrationVerdict.Good
                : accuracy >= FairAccuracy && ratio >= FairSeparationToNoise ? CalibrationVerdict.Fair
                : CalibrationVerdict.Poor;

            var detail = string.Format(CultureInfo.InvariantCulture,
                "{0} of {1} recent confident hours classified correctly ({2:0}%). Scatter +/-{3:0.0} C clear, +/-{4:0.0} C overcast; baselines {5:0.0} C apart ({6:0.0}x the scatter).",
                correct, test.Count, accuracy * 100, clearSpread, overcastSpread, separation, ratio);

            return new SkyCalibrationQuality {
                Verdict = verdict,
                TestedHours = test.Count,
                CorrectHours = correct,
                ClearSpread = clearSpread,
                OvercastSpread = overcastSpread,
                Separation = separation,
                SeparationToNoise = ratio,
                Headline = verdict.ToString(),
                Detail = detail
            };
        }

        // Median absolute deviation from the fitted baseline, in degrees.
        private static double Spread(IEnumerable<SkyHistoryRecord> anchors, Func<double> baseline) {
            var residuals = anchors.Select(r => Math.Abs(r.Sky - baseline())).ToList();
            return residuals.Count == 0 ? double.NaN : SkyCalibration.Median(residuals);
        }
    }
}
