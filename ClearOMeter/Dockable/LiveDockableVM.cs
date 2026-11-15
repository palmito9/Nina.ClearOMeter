using NINA.Equipment.Interfaces.Mediator;
using NINA.Equipment.Interfaces.ViewModel;
using NINA.Profile.Interfaces;
using OxyPlot;
using System;
using System.ComponentModel.Composition;

namespace NINA.Plugin.ClearOMeter.Dockable {

    // What the station is measuring right now, against the clear/cloudy/overcast bands. Degrees or percent according
    // to the live source setting - the chart builder already follows it, panel included.
    [Export(typeof(IDockableVM))]
    public class LiveDockableVM : ChartDockableVM {

        // Long enough to show the trend that matters for a go/no-go call, short enough that the line is still readable.
        public static readonly TimeSpan Window = TimeSpan.FromHours(2);

        [ImportingConstructor]
        public LiveDockableVM(IProfileService profileService, IWeatherDataMediator weatherDataMediator)
            : base(profileService, weatherDataMediator, "Clear-O-Meter Live", "ClearOMeterPartlyCloudySVG") {
        }

        protected override PlotModel Build() {
            return runtime.BuildLiveChart(Window);
        }
    }
}
