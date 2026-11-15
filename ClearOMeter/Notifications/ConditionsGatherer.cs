using NINA.Astrometry;
using NINA.Equipment.Interfaces.Mediator;
using NINA.Plugin.ClearOMeter.Settings;
using System;

namespace NINA.Plugin.ClearOMeter.Notifications {

    // Collects the conditions line's inputs: live weather from the connected device, sun and moon from N.I.N.A.'s
    // astrometry for the configured site. Shared by Notify Conditions and by the waiting instruction's periodic
    // report, so the two can never describe the same moment differently.
    public static class ConditionsGatherer {

        public static ConditionsData Gather(SiteLocation site, IWeatherDataMediator weatherDataMediator) {
            var observer = new ObserverInfo { Latitude = site.Latitude, Longitude = site.Longitude, Elevation = site.Elevation };
            var now = DateTime.Now;

            var moonAltitude = AstroUtil.GetMoonAltitude(now, observer);
            var moonLater = AstroUtil.GetMoonAltitude(now.AddMinutes(10), observer);
            var illumination = AstroUtil.GetMoonIllumination(now, observer);
            var illuminationLater = AstroUtil.GetMoonIllumination(now.AddHours(12), observer);

            var weather = weatherDataMediator?.GetInfo();
            var connected = weather?.Connected == true;

            return new ConditionsData {
                SunAltitude = AstroUtil.GetSunAltitude(now, observer),
                MoonAltitude = moonAltitude,
                MoonRising = moonLater >= moonAltitude,
                MoonIllumination = illumination,
                MoonWaxing = illuminationLater >= illumination,
                SkyQuality = connected ? weather.SkyQuality : double.NaN,
                CloudCover = connected ? weather.CloudCover : double.NaN,
                SkyTemperature = connected ? weather.SkyTemperature : double.NaN,
                Temperature = connected ? weather.Temperature : double.NaN,
                DewPoint = connected ? weather.DewPoint : double.NaN,
                Humidity = connected ? weather.Humidity : double.NaN,
                WindSpeed = connected ? weather.WindSpeed : double.NaN,
                WindGust = connected ? weather.WindGust : double.NaN
            };
        }
    }
}
