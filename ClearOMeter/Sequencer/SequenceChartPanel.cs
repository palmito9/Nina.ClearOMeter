using NINA.Core.Utility;
using OxyPlot;
using System;

namespace NINA.Plugin.ClearOMeter.Sequencer {

    // The charts shown on a sequence block: two thumbnails while collapsed, two full charts while expanded.
    // Shared by the conditions and by Wait Until Clear Forecast so both behave identically.
    //
    // OxyPlot binds a PlotModel to exactly one PlotView. Collapsing a parent instruction set destroys the view and
    // expanding it builds a new one, which would re-bind a model the old view still holds - "This PlotModel is already
    // in use by some other PlotView control". A model that is still attached is therefore replaced rather than reused.
    public sealed class SequenceChartPanel : BaseINPC {
        private readonly ClearOMeterRuntime runtime;
        private readonly TimeSpan liveWindow;
        private readonly int forecastPastHours;
        private readonly int forecastFutureHours;

        public SequenceChartPanel(ClearOMeterRuntime runtime, TimeSpan liveWindow, int forecastPastHours, int forecastFutureHours) {
            this.runtime = runtime;
            this.liveWindow = liveWindow;
            this.forecastPastHours = forecastPastHours;
            this.forecastFutureHours = forecastFutureHours;
        }

        // Redrawn no faster than N.I.N.A.'s device polling rate, which is the rate at which new data can arrive.
        public static readonly TimeSpan MinimumRefreshInterval = TimeSpan.FromSeconds(5);

        private TimeSpan RefreshInterval {
            get {
                var polling = runtime.Settings.DevicePollingInterval;
                return polling < MinimumRefreshInterval ? MinimumRefreshInterval : polling;
            }
        }

        private PlotModel liveSparkline;
        private PlotModel forecastSparkline;
        private PlotModel liveChart;
        private PlotModel forecastChart;
        private DateTime lastRefresh = DateTime.MinValue;
        private int lastRevision = -1;

        public PlotModel LiveSparklineModel {
            get {
                liveSparkline = Detached(liveSparkline, () => runtime.BuildLiveSparkline(liveWindow));
                return liveSparkline;
            }
            private set {
                liveSparkline = value;
                RaisePropertyChanged();
            }
        }

        public PlotModel ForecastSparklineModel {
            get {
                forecastSparkline = Detached(forecastSparkline, () => runtime.BuildForecastSparkline(0, forecastFutureHours));
                return forecastSparkline;
            }
            private set {
                forecastSparkline = value;
                RaisePropertyChanged();
            }
        }

        public PlotModel LiveChartModel {
            get {
                liveChart = Detached(liveChart, () => runtime.BuildLiveChart(liveWindow));
                return liveChart;
            }
            private set {
                liveChart = value;
                RaisePropertyChanged();
            }
        }

        public PlotModel ForecastChartModel {
            get {
                forecastChart = Detached(forecastChart, () => runtime.BuildForecastChart(forecastPastHours, forecastFutureHours));
                return forecastChart;
            }
            private set {
                forecastChart = value;
                RaisePropertyChanged();
            }
        }

        public void Refresh(bool expanded, bool force = false) {
            try {
                var now = DateTime.UtcNow;
                var revision = runtime.Settings.Revision;
                var settingsChanged = revision != lastRevision;
                if (!force && !settingsChanged && liveSparkline != null && now - lastRefresh < RefreshInterval) {
                    return;
                }
                lastRefresh = now;
                lastRevision = revision;
                LiveSparklineModel = runtime.BuildLiveSparkline(liveWindow);
                ForecastSparklineModel = runtime.BuildForecastSparkline(0, forecastFutureHours);
                if (expanded) {
                    LiveChartModel = runtime.BuildLiveChart(liveWindow);
                    ForecastChartModel = runtime.BuildForecastChart(forecastPastHours, forecastFutureHours);
                }
            } catch (Exception ex) {
                Logger.Error("Clear-O-Meter: building the sequence block charts failed", ex);
            }
        }

        private static PlotModel Detached(PlotModel cached, Func<PlotModel> build) {
            return cached == null || cached.PlotView != null ? build() : cached;
        }
    }
}
