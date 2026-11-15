using OxyPlot.Axes;
using System;

namespace NINA.Plugin.ClearOMeter.Forecast {

    // OxyPlot's DateTimeAxis chooses its step from a fixed ladder whose hour rungs are one, four, eight and twelve -
    // nothing between one hour and four. A night in a narrow panel therefore jumps straight from hourly labels to
    // four-hourly, which is coarser than the width actually calls for. This fills in the two missing rungs and
    // otherwise defers to the base class, so every other interval type behaves exactly as it always did.
    public sealed class HourAxis : DateTimeAxis {

        // Ascending, and only the rungs missing below four hours - above that the base ladder is spaced fine.
        private static readonly double[] Candidates = {
            1d / 24d,
            2d / 24d,
            3d / 24d
        };

        protected override double CalculateActualInterval(double availableSize, double maxIntervalSize,
                double minIntervalCount, double maxIntervalCount) {
            // Base first, so it still sets its own interval-type state; the step it returns is only ever replaced by a
            // finer one, never a coarser one, and only when the base class's own fit test allows it.
            var chosen = base.CalculateActualInterval(availableSize, maxIntervalSize, minIntervalCount, maxIntervalCount);
            var cap = Math.Min(maxIntervalCount, Math.Max((int)(availableSize / maxIntervalSize), 2));
            return ChooseInterval(chosen, Math.Abs(ClipMinimum - ClipMaximum), cap);
        }

        // The finest candidate that still fits, when that is finer than the step the base class could express. The fit
        // test is the base class's own - fewer intervals than the label count the available width allows.
        public static double ChooseInterval(double baseInterval, double range, double maxIntervalCount) {
            if (range <= 0 || maxIntervalCount <= 0) {
                return baseInterval;
            }
            foreach (var candidate in Candidates) {
                if (candidate >= baseInterval) {
                    break;
                }
                if (range / candidate < maxIntervalCount) {
                    return candidate;
                }
            }
            return baseInterval;
        }
    }
}
