using NINA.Plugin.ClearOMeter.Settings;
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
    // The check replays the newest part of the history the way the plugin lived through it: each day is judged by the
    // calibration as it stood when that day began, fitted on the hours before it and never on the day itself, so the
    // fit is always scored on hours it has not seen. "The hours before it" are the most recent MaxPriorHours of them,
    // room for the anchor window and for every anchor the fit would take, at a fraction of the cost of refitting on
    // the whole record for every day. Only night hours the forecast was confident about are scored -
    // clear on the sensor's weights at or below ConfidentClear, overcast at or above ConfidentOvercast - and the two
    // are fixed, so a generous clear threshold for imaging does not count a part-cloudy hour as one that should read
    // clear.
    //
    // Two numbers decide the verdict:
    //   Accuracy         - share of those hours the live rule reads as the forecast did: Clear, or Overcast.
    //   Separation/noise - how far above clear an overcast sky sits, compared with how far readings scatter around
    //                      their own level. A large gap with tight scatter classifies reliably; a small one does not.
    public static class SkyCalibrationQualityCheck {
        public const double TrainingShare = 0.7;
        public const int MinTestAnchors = 10;
        public const double ConfidentClear = 20d;
        public const double ConfidentOvercast = 80d;
        public const int MaxPriorHours = 3000;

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

            var current = SkyCalibration.Fit(labelled, clearMaxPercent, overcastMinPercent);
            var split = (int)(labelled.Count * TrainingShare);

            var correct = 0;
            var tested = 0;
            var nights = 0;
            var clearResiduals = new List<double>();
            var overcastResiduals = new List<double>();
            var before = 0;
            foreach (var day in labelled.Skip(split).GroupBy(r => r.HourStartUtc.Date)) {
                while (before < labelled.Count && labelled[before].HourStartUtc < day.Key) {
                    before++;
                }
                var from = Math.Max(0, before - MaxPriorHours);
                var fit = SkyCalibration.Fit(labelled.Skip(from).Take(before - from), clearMaxPercent, overcastMinPercent);
                if (!fit.IsValid) {
                    continue;
                }
                var judged = false;
                foreach (var record in day) {
                    if (SkyCalibration.BandFor(record.SunAltitude) != SunBand.Night) {
                        continue;
                    }
                    var shouldReadClear = record.ModelCloudCover.Value <= ConfidentClear;
                    if (!shouldReadClear && record.ModelCloudCover.Value < ConfidentOvercast) {
                        continue;
                    }
                    var context = SkyContext.From(record);
                    var (clearTo, overcastFrom) = fit.Boundaries(context);
                    if (double.IsNaN(clearTo) || double.IsNaN(overcastFrom)) {
                        continue;
                    }
                    var state = SkyStateBlender.ClassifyTemperature(record.Sky, clearTo, overcastFrom, SkyState.Unknown);
                    tested++;
                    judged = true;
                    if (shouldReadClear) {
                        clearResiduals.Add(Math.Abs(record.Sky - fit.ClearBaseline(context)));
                        if (state == SkyState.Clear) {
                            correct++;
                        }
                    } else {
                        overcastResiduals.Add(Math.Abs(record.Sky - fit.OvercastBaseline(context)));
                        if (state == SkyState.Overcast) {
                            correct++;
                        }
                    }
                }
                if (judged) {
                    nights++;
                }
            }

            if (current.ClearSamples < MinAnchorsToJudge || current.OvercastSamples < MinAnchorsToJudge) {
                return NotEnough(current, tested);
            }

            // Enough history, but no usable fit: the readings do not separate clear from overcast hours at all.
            // That is a real verdict on the sensor, not missing data, so do not report it as "not enough yet".
            if (!current.IsValid) {
                return new SkyCalibrationQuality {
                    Verdict = CalibrationVerdict.Poor,
                    TestedHours = tested,
                    Headline = "Poor",
                    Detail = $"the recorded readings do not separate clear from overcast hours ({current.Status}). The manual thresholds stay in use."
                };
            }

            if (tested < MinTestAnchors) {
                return NotEnough(current, tested);
            }

            var clearSpread = SkyCalibration.Median(clearResiduals);
            var overcastSpread = SkyCalibration.Median(overcastResiduals);
            var night = current.FitFor(SunBand.Night);
            var separation = night != null ? night.OvercastExcess : current.OvercastBaseline() - current.ClearBaseline();
            var noise = Math.Max(Math.Max(double.IsNaN(clearSpread) ? 0d : clearSpread, double.IsNaN(overcastSpread) ? 0d : overcastSpread), 0.1);
            var ratio = separation / noise;

            var accuracy = (double)correct / tested;
            var verdict = accuracy >= GoodAccuracy && ratio >= GoodSeparationToNoise ? CalibrationVerdict.Good
                : accuracy >= FairAccuracy && ratio >= FairSeparationToNoise ? CalibrationVerdict.Fair
                : CalibrationVerdict.Poor;

            var detail = string.Format(CultureInfo.InvariantCulture,
                "{0} of {1} confident night hours read right over the last {2} nights recorded ({3:0}%), each by the calibration as it stood that night. Scatter +/-{4:0.0} C clear, +/-{5:0.0} C overcast; overcast sits {6:0.0} C above clear ({7:0.0}x the scatter).",
                correct, tested, nights, accuracy * 100, clearSpread, overcastSpread, separation, ratio);

            return new SkyCalibrationQuality {
                Verdict = verdict,
                TestedHours = tested,
                CorrectHours = correct,
                ClearSpread = clearSpread,
                OvercastSpread = overcastSpread,
                Separation = separation,
                SeparationToNoise = ratio,
                Headline = verdict.ToString(),
                Detail = detail
            };
        }

        private static SkyCalibrationQuality NotEnough(SkyCalibrationResult current, int tested) {
            return new SkyCalibrationQuality {
                Verdict = CalibrationVerdict.NotEnoughData,
                TestedHours = tested,
                Headline = "Not enough history to check yet",
                Detail = $"{current.ClearSamples}/{MinAnchorsToJudge} clear and "
                    + $"{current.OvercastSamples}/{MinAnchorsToJudge} overcast hours to judge on, "
                    + $"{tested}/{MinTestAnchors} recent confident night hours to test against"
            };
        }
    }
}
