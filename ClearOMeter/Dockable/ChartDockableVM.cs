using NINA.Core.Utility;
using NINA.Equipment.Interfaces.Mediator;
using NINA.Plugin.ClearOMeter.Sequencer;
using NINA.Profile.Interfaces;
using NINA.WPF.Base.ViewModel;
using OxyPlot;
using System;
using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace NINA.Plugin.ClearOMeter.Dockable {

    // Shared plumbing for the imaging-tab panels: one chart, redrawn on a timer that only runs while the panel is
    // visible. A hidden dockable is still alive and would otherwise rebuild a chart nobody is looking at on every
    // device poll, all night. Settings changes redraw straight away rather than waiting for the next tick, the same
    // way the options page does.
    public abstract class ChartDockableVM : DockableVM {
        protected readonly ClearOMeterRuntime runtime;
        private readonly DispatcherTimer timer;
        private readonly string iconKey;
        private PlotModel model;

        protected ChartDockableVM(IProfileService profileService, IWeatherDataMediator weatherDataMediator,
                string title, string iconKey) : base(profileService) {
            runtime = ClearOMeterRuntime.Get(profileService, weatherDataMediator);
            Title = title;
            this.iconKey = iconKey;

            // PluginLoader.Compose builds the dockables with ComposeParts and only merges the plugin's resource
            // dictionaries afterwards, so the icon does not exist yet at this point and the base class's puzzle piece
            // would be what showed. Queued at idle priority, it is picked up once loading has finished.
            Application.Current?.Dispatcher.BeginInvoke((Action)ResolveIcon, DispatcherPriority.ApplicationIdle);

            // Started here rather than when the panel becomes visible: DockableVM's own constructor has already
            // set IsVisible before this one runs, so that change is never announced to the handler below and a
            // timer waiting for it would never start at all - leaving the chart on whatever time it was first
            // drawn at. The tick is what checks visibility instead, and costs nothing while the panel is hidden.
            //
            // Bound to the application's dispatcher by name, not to the current one: plugins are composed off the UI
            // thread, and a timer on the constructing thread's dispatcher - which nothing ever pumps - never ticks.
            // That froze both panels on their first draw, time axis and all.
            var dispatcher = Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;
            timer = new DispatcherTimer(RefreshInterval, DispatcherPriority.Background, (s, e) => Tick(), dispatcher);
            timer.Start();

            PropertyChanged += OnOwnPropertyChanged;
            runtime.Settings.PropertyChanged += OnSettingsChanged;
            runtime.SkyState.PropertyChanged += OnSkyStateChanged;
        }

        // Never faster than N.I.N.A. can deliver a new reading, which is what the device polling interval sets.
        private TimeSpan RefreshInterval {
            get {
                var polling = runtime.Settings.DevicePollingInterval;
                return polling < SequenceChartPanel.MinimumRefreshInterval ? SequenceChartPanel.MinimumRefreshInterval : polling;
            }
        }

        protected abstract PlotModel Build();

        // OxyPlot binds a model to exactly one PlotView. Hiding the panel tears the view down and showing it builds a
        // new one, which would re-bind a model the old view still holds - "This PlotModel is already in use by some
        // other PlotView control". A model that is still attached is therefore replaced rather than handed back.
        public PlotModel Model {
            get {
                if (model == null || model.PlotView != null) {
                    model = SafeBuild() ?? model;
                }
                return model;
            }
            private set {
                model = value;
                RaisePropertyChanged();
            }
        }

        public string Headline => runtime.SkyState.StatusHeadline;

        public string Detail => runtime.SkyState.StatusDetail;

        public string Tonight => runtime.TonightSummary(DateTime.Now);

        public string TonightTooltip => ClearOMeterRuntime.TonightTooltip;

        private void ResolveIcon() {
            if (Application.Current?.TryFindResource(iconKey) is GeometryGroup geometry) {
                ImageGeometry = geometry;
            } else {
                Logger.Warning($"Clear-O-Meter: panel icon '{iconKey}' not found, keeping the default");
            }
        }

        // A hidden dockable is still alive, and rebuilding a chart nobody is looking at on every tick all night is
        // wasted work - so the tick draws only while the panel is on screen, and the panel redraws at once when it
        // comes back rather than waiting out an interval with a stale chart.
        //
        // "On screen" is not IsVisible alone. The dock manager clears that flag on every anchorable while loading the
        // saved layout and only restores it for the ones the layout names, so a panel can be open in front of you
        // with the flag still false - and then nothing here would ever redraw it. A model with a view attached to it
        // is the direct evidence that something is displaying this chart, so either is taken as reason enough.
        private void Tick() {
            if (!OnScreen) {
                return;
            }
            timer.Interval = RefreshInterval;
            Refresh();
        }

        private bool OnScreen => IsVisible || model?.PlotView != null;

        private void OnOwnPropertyChanged(object sender, PropertyChangedEventArgs e) {
            if (e.PropertyName == nameof(IsVisible) && IsVisible) {
                Refresh();
            }
        }

        private void OnSettingsChanged(object sender, PropertyChangedEventArgs e) {
            timer.Interval = RefreshInterval;
            if (OnScreen) {
                Refresh();
            }
        }

        // An evaluation is also what brings in a forecast refetched after a model change, so the night's summary is
        // re-read with it.
        private void OnSkyStateChanged(object sender, PropertyChangedEventArgs e) {
            OnUiThread(() => {
                RaisePropertyChanged(nameof(Headline));
                RaisePropertyChanged(nameof(Detail));
                RaisePropertyChanged(nameof(Tonight));
            });
        }

        // The label under the chart is worked out from the same forecast and thresholds as the chart, so it is
        // re-read on every redraw; otherwise it keeps whatever it said when the panel was first shown.
        private void Refresh() {
            var built = SafeBuild();
            if (built != null) {
                OnUiThread(() => {
                    Model = built;
                    RaisePropertyChanged(nameof(Tonight));
                });
            }
        }

        private PlotModel SafeBuild() {
            try {
                return Build();
            } catch (Exception ex) {
                Logger.Error($"Clear-O-Meter: rebuilding the {Title} panel failed", ex);
                return null;
            }
        }

        // Settings and sky-state notifications arrive from the background evaluation loop, the chart is bound to a view.
        private static void OnUiThread(Action action) {
            var app = Application.Current;
            if (app?.Dispatcher != null && !app.Dispatcher.CheckAccess()) {
                app.Dispatcher.BeginInvoke(action);
            } else {
                action();
            }
        }
    }
}
