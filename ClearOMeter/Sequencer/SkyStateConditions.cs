using Newtonsoft.Json;
using NINA.Core.Enum;
using NINA.Core.Utility;
using NINA.Equipment.Interfaces.Mediator;
using NINA.Plugin.ClearOMeter.Settings;
using NINA.Profile.Interfaces;
using NINA.Sequencer.Conditions;
using NINA.Sequencer.SequenceItem;
using NINA.Sequencer.Utility;
using NINA.Sequencer.Validations;
using System;
using System.Collections.Generic;
using System.ComponentModel.Composition;
using System.Globalization;
using System.Threading.Tasks;
using System.Windows;

namespace NINA.Plugin.ClearOMeter.Sequencer {

    [JsonObject(MemberSerialization.OptIn)]
    public abstract class SkyStateCondition : SequenceCondition, IValidatable {
        protected readonly IProfileService profileService;
        protected readonly IWeatherDataMediator weatherDataMediator;
        protected readonly ClearOMeterRuntime runtime;

        protected SkyStateCondition(IProfileService profileService, IWeatherDataMediator weatherDataMediator) {
            this.profileService = profileService;
            this.weatherDataMediator = weatherDataMediator;
            runtime = ClearOMeterRuntime.Get(profileService, weatherDataMediator);
            Charts = new SequenceChartPanel(runtime, LiveWindow, ChartPastHours, ChartFutureHours);
            ConditionWatchdog = new ConditionWatchdog(InterruptWhenNotMatching, TimeSpan.FromSeconds(15));
        }

        // A shorter window than the options page: inside a running sequence what matters is the hours just ahead.
        public const int ChartPastHours = 2;
        public const int ChartFutureHours = 24;

        // The thumbnail is only a couple of centimetres wide, so it shows the hours ahead and just enough of the
        // past for the "now" mark to stand clear of the left edge.
        public const int SparklinePastHours = 1;

        public static readonly TimeSpan LiveWindow = TimeSpan.FromMinutes(90);

        protected abstract SkyState TargetState { get; }

        // Whether the loop keeps running. Equality by default; a negated condition overrides it.
        protected virtual bool Matches(SkyState state) {
            return state == TargetState;
        }

        private bool showForecast;

        // Collapsed by default - the chart is opt-in per condition, and it is only built while it is open.
        [JsonProperty]
        public bool ShowForecast {
            get => showForecast;
            set {
                showForecast = value;
                RaisePropertyChanged();
                RaisePropertyChanged(nameof(ChartsVisibility));
                RaisePropertyChanged(nameof(SparklineVisibility));
                Charts.Refresh(showForecast, force: true);
            }
        }

        // Spelled out on the block: the rule, the current state, and what that means for the loop right now.
        public virtual string RuleText => $"While {TargetState}";

        // What the device is reading and what it comes to, which is all these conditions act on.
        public string LiveText => runtime.SkyState.LiveSummary;

        // The full charts and the thumbnails are the same thing at two sizes, so only one of them is ever shown.
        public Visibility ChartsVisibility => ShowForecast ? Visibility.Visible : Visibility.Collapsed;

        public Visibility SparklineVisibility => ShowForecast ? Visibility.Collapsed : Visibility.Visible;

        private SkyState currentState = SkyState.Unknown;

        public SkyState CurrentState {
            get => currentState;
            protected set {
                currentState = value;
                RaisePropertyChanged();
            }
        }

        private string statusText = string.Empty;

        public string StatusText {
            get => statusText;
            protected set {
                statusText = value;
                RaisePropertyChanged();
            }
        }

        private IList<string> issues = new List<string>();

        public IList<string> Issues {
            get => issues;
            set {
                issues = value;
                RaisePropertyChanged();
            }
        }

        public bool Validate() {
            // This condition reads the weather device and nothing else, so with no device there is no state and
            // the loop can only end. Better to say why on the block than to have it stop for no visible reason.
            var i = new List<string>();
            if (runtime.Settings.LiveSource == LiveSkySource.None) {
                i.Add("No live sky source is selected in the Clear-O-Meter options, so the sky state is never known");
            } else if (!runtime.LiveSky.Connected) {
                i.Add("Weather device not connected");
            }
            Issues = i;

            // Refresh the displayed state here as well: N.I.N.A. runs a background validation timer, so this is what
            // keeps the sequencer showing the current state while the sequence is not running. Reads the last state
            // evaluated by the background loop rather than forcing one, so that the UI thread never blocks on a fetch.
            RefreshDisplay(runtime.SkyState.State);

            // Return true even when disconnected so that the loop is evaluated and ends on the Unknown state
            return true;
        }

        public SequenceChartPanel Charts { get; }

        private void RefreshDisplay(SkyState state) {
            CurrentState = state;
            StatusText = runtime.SkyState.StatusText;
            RaisePropertyChanged(nameof(LiveText));
            Charts.Refresh(ShowForecast);
        }

        public override bool Check(ISequenceItem previousItem, ISequenceItem nextItem) {
            var state = runtime.SkyState.GetState();
            RefreshDisplay(state);
            var matches = Matches(state);
            if (!matches && IsActive()) {
                Logger.Info($"{GetType().Name} finished. Sky state={state} ({runtime.SkyState.LastReason})");
            }
            return matches;
        }

        public override void AfterParentChanged() {
            if (Parent == null) {
                SequenceBlockTeardown();
            } else {
                if (Parent.Status == SequenceEntityStatus.RUNNING) {
                    SequenceBlockInitialize();
                }
            }
        }

        public override void SequenceBlockTeardown() {
            try { ConditionWatchdog?.Cancel(); } catch { }
        }

        public override void SequenceBlockInitialize() {
            ConditionWatchdog?.Start();
        }

        private async Task InterruptWhenNotMatching() {
            if (!Check(null, null)) {
                if (Parent != null) {
                    if (ItemUtility.IsInRootContainer(Parent) && Parent.Status == SequenceEntityStatus.RUNNING && Status != SequenceEntityStatus.DISABLED) {
                        Logger.Info($"Sky state {CurrentState} no longer satisfies \"{RuleText}\" - Interrupting current Instruction Set");
                        await Parent.Interrupt();
                    }
                }
            }
        }

        public override string ToString() {
            return $"Condition: {GetType().Name}, Rule: {RuleText}, Current: {CurrentState}";
        }
    }

    [ExportMetadata("Name", "Loop While Clear")]
    [ExportMetadata("Description", "Loops while the weather device reads Clear")]
    [ExportMetadata("Icon", "ClearOMeterClearSVG")]
    [ExportMetadata("Category", "Clear-O-Meter")]
    [Export(typeof(ISequenceCondition))]
    [JsonObject(MemberSerialization.OptIn)]
    public class LoopWhileClear : SkyStateCondition {

        [ImportingConstructor]
        public LoopWhileClear(IProfileService profileService, IWeatherDataMediator weatherDataMediator) : base(profileService, weatherDataMediator) {
        }

        private LoopWhileClear(LoopWhileClear cloneMe) : this(cloneMe.profileService, cloneMe.weatherDataMediator) {
            CopyMetaData(cloneMe);
        }

        protected override SkyState TargetState => SkyState.Clear;

        public override object Clone() {
            return new LoopWhileClear(this) {
                ShowForecast = ShowForecast
            };
        }
    }

    [ExportMetadata("Name", "Loop While Not Clear")]
    [ExportMetadata("Description", "Loops while the weather device reads anything but Clear, including unknown")]
    [ExportMetadata("Icon", "ClearOMeterNotClearSVG")]
    [ExportMetadata("Category", "Clear-O-Meter")]
    [Export(typeof(ISequenceCondition))]
    [JsonObject(MemberSerialization.OptIn)]
    public class LoopWhileNotClear : SkyStateCondition {

        [ImportingConstructor]
        public LoopWhileNotClear(IProfileService profileService, IWeatherDataMediator weatherDataMediator) : base(profileService, weatherDataMediator) {
        }

        private LoopWhileNotClear(LoopWhileNotClear cloneMe) : this(cloneMe.profileService, cloneMe.weatherDataMediator) {
            CopyMetaData(cloneMe);
        }

        protected override SkyState TargetState => SkyState.Clear;

        // Unknown counts as not clear: a lost reading must not be taken for good weather and end the loop.
        public static bool IsNotClear(SkyState state) {
            return state != SkyState.Clear;
        }

        protected override bool Matches(SkyState state) {
            return IsNotClear(state);
        }

        public override string RuleText => "While Not Clear";

        public override object Clone() {
            return new LoopWhileNotClear(this) {
                ShowForecast = ShowForecast
            };
        }
    }

    [ExportMetadata("Name", "Loop While Cloudy")]
    [ExportMetadata("Description", "Loops while the weather device reads Cloudy")]
    [ExportMetadata("Icon", "ClearOMeterPartlyCloudySVG")]
    [ExportMetadata("Category", "Clear-O-Meter")]
    [Export(typeof(ISequenceCondition))]
    [JsonObject(MemberSerialization.OptIn)]
    public class LoopWhileCloudy : SkyStateCondition {

        [ImportingConstructor]
        public LoopWhileCloudy(IProfileService profileService, IWeatherDataMediator weatherDataMediator) : base(profileService, weatherDataMediator) {
        }

        private LoopWhileCloudy(LoopWhileCloudy cloneMe) : this(cloneMe.profileService, cloneMe.weatherDataMediator) {
            CopyMetaData(cloneMe);
        }

        protected override SkyState TargetState => SkyState.Cloudy;

        public override object Clone() {
            return new LoopWhileCloudy(this) {
                ShowForecast = ShowForecast
            };
        }
    }

    [ExportMetadata("Name", "Loop While Overcast")]
    [ExportMetadata("Description", "Loops while the weather device reads Overcast")]
    [ExportMetadata("Icon", "ClearOMeterOvercastSVG")]
    [ExportMetadata("Category", "Clear-O-Meter")]
    [Export(typeof(ISequenceCondition))]
    [JsonObject(MemberSerialization.OptIn)]
    public class LoopWhileOvercast : SkyStateCondition {

        [ImportingConstructor]
        public LoopWhileOvercast(IProfileService profileService, IWeatherDataMediator weatherDataMediator) : base(profileService, weatherDataMediator) {
        }

        private LoopWhileOvercast(LoopWhileOvercast cloneMe) : this(cloneMe.profileService, cloneMe.weatherDataMediator) {
            CopyMetaData(cloneMe);
        }

        protected override SkyState TargetState => SkyState.Overcast;

        public override object Clone() {
            return new LoopWhileOvercast(this) {
                ShowForecast = ShowForecast
            };
        }
    }
}
