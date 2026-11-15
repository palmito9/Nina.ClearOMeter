using NINA.Plugin.ClearOMeter.Forecast;
using NINA.Plugin.ClearOMeter.Settings;
using System;
using System.Globalization;

namespace NINA.Plugin.ClearOMeter.Sky {

    // Turns a live cloud percentage into a state. The only judgement the plugin makes about the sky it can see.
    public static class SkyStateBlender {

        public static SkyState Classify(double percent, double clearMax, double overcastMin) {
            if (double.IsNaN(percent)) {
                return SkyState.Unknown;
            }
            if (percent >= overcastMin) {
                return SkyState.Overcast;
            }
            if (percent <= clearMax) {
                return SkyState.Clear;
            }
            return SkyState.Cloudy;
        }
    }

    // A change between known states is only published after it has been observed on 'requiredAgreement'
    // consecutive evaluations. Unknown is published immediately in both directions: losing the reading must end
    // loops without delay, and regaining one should not cost a wait for something there is no doubt about.
    public sealed class SkyStateDebouncer {
        private SkyState? published;
        private SkyState candidate;
        private int candidateCount;

        public SkyStateDebouncer(int requiredAgreement) {
            RequiredAgreement = requiredAgreement;
        }

        public int RequiredAgreement { get; set; }

        public SkyState State => published ?? SkyState.Unknown;

        public SkyState Push(SkyState state) {
            // Immediate in three cases: the first reading of all, losing the reading, and getting one back. The
            // agreement count is there to stop the state flapping between Clear, Cloudy and Overcast on a sensor
            // that sits near a threshold - coming out of Unknown there is nothing to flap against, and making a
            // device that has just connected wait several evaluations before it says anything is only a delay.
            if (published == null || published.Value == SkyState.Unknown
                    || state == SkyState.Unknown || RequiredAgreement <= 1) {
                published = state;
                candidateCount = 0;
                return published.Value;
            }
            if (state == published.Value) {
                candidateCount = 0;
                return published.Value;
            }
            if (state == candidate && candidateCount > 0) {
                candidateCount++;
            } else {
                candidate = state;
                candidateCount = 1;
            }
            if (candidateCount >= RequiredAgreement) {
                published = state;
                candidateCount = 0;
            }
            return published.Value;
        }

        public void Reset() {
            published = null;
            candidateCount = 0;
        }
    }
}
