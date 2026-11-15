using NINA.Equipment.Interfaces.Mediator;
using NINA.Equipment.Interfaces.ViewModel;
using NINA.Plugin.ClearOMeter.Forecast;
using NINA.Profile.Interfaces;
using OxyPlot;
using System.ComponentModel.Composition;

namespace NINA.Plugin.ClearOMeter.Dockable {

    // Forecast cloud cover and precipitation for the night in hand, with the measured sky overlaid. Narrower than the
    // options page on purpose: while imaging, the question is what the rest of this night does, and a two-day window
    // squeezed into a dockable spends most of its width on nights that are not the one being worked.
    [Export(typeof(IDockableVM))]
    public class ForecastDockableVM : ChartDockableVM {

        [ImportingConstructor]
        public ForecastDockableVM(IProfileService profileService, IWeatherDataMediator weatherDataMediator)
            : base(profileService, weatherDataMediator, "Clear-O-Meter Forecast", "ClearOMeterSVG") {
        }

        // Below this the degree labels cost the forecast more width than they are worth while imaging.
        public const double DegreeAxisMinWidth = 700d;

        protected override PlotModel Build() {
            var model = runtime.BuildNightForecastChart(ClearOMeterPlugin.ChartPastHours, runtime.Settings.ChartForecastDays * 24);
            if (model is ForecastPlotModel forecast) {
                forecast.DegreeAxisMinWidth = DegreeAxisMinWidth;
            }
            return model;
        }
    }
}
