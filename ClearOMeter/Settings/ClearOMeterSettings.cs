using NINA.Core.Utility;
using NINA.Plugin.ClearOMeter.Forecast;
using NINA.Profile;
using NINA.Profile.Interfaces;
using System;
using System.Runtime.CompilerServices;

namespace NINA.Plugin.ClearOMeter.Settings {

    public readonly record struct SiteLocation(double Latitude, double Longitude, double Elevation, bool IsManual);

    public class ClearOMeterSettings : BaseINPC {
        private readonly IProfileService profileService;
        private readonly IPluginOptionsAccessor accessor;

        public ClearOMeterSettings(IProfileService profileService) {
            this.profileService = profileService;
            accessor = new PluginOptionsAccessor(profileService, PluginOptionsAccessor.GetAssemblyGuid(typeof(ClearOMeterSettings)).Value);
            profileService.ProfileChanged += (s, e) => RaisePropertyChanged(string.Empty);
            profileService.LocationChanged += (s, e) => RaisePropertyChanged(nameof(Site));

            // Anything that changes a setting bumps the revision, including a profile switch.
            PropertyChanged += (s, e) => {
                if (e.PropertyName != nameof(Revision)) {
                    Revision++;
                }
            };
        }

        // Incremented on every change. Sequence blocks compare it on their own refresh tick instead of subscribing,
        // which keeps a dragged-and-deleted block from leaving a handler behind on this long-lived object.
        public int Revision { get; private set; }

        public Guid ProfileId => profileService.ActiveProfile.Id;

        public string ProfileName => profileService.ActiveProfile.Name;

        // N.I.N.A. polls weather devices at this rate and pushes each reading to consumers, so it is also the rate at
        // which this plugin can see anything new: sampling, evaluation and the live chart all follow it.
        public TimeSpan DevicePollingInterval {
            get {
                var seconds = profileService.ActiveProfile.ApplicationSettings.DevicePollingInterval;
                return TimeSpan.FromSeconds(Math.Max(1d, seconds));
            }
        }

        public SiteLocation Site {
            get {
                if (UseManualLocation) {
                    return new SiteLocation(ManualLatitude, ManualLongitude, ManualElevation, true);
                }
                var astrometry = profileService.ActiveProfile.AstrometrySettings;
                return new SiteLocation(astrometry.Latitude, astrometry.Longitude, astrometry.Elevation, false);
            }
        }

        public double MaxCloudCoverPercent {
            get => accessor.GetValueDouble(nameof(MaxCloudCoverPercent), 20d);
            set => SetDouble(value);
        }

        public double MaxPrecipitationProbabilityPercent {
            get => accessor.GetValueDouble(nameof(MaxPrecipitationProbabilityPercent), 20d);
            set => SetDouble(value);
        }

        public double OvercastCloudCoverPercent {
            get => accessor.GetValueDouble(nameof(OvercastCloudCoverPercent), 80d);
            set => SetDouble(value);
        }

        // How far ahead the options-page chart is drawn. Every period the API can serve is offered, whatever a
        // given model actually delivers: a model's horizon is its own business and can change without notice, so
        // asking for more than it has is not an error - the chart simply ends where the data does.
        public int ChartForecastDays {
            get => Math.Clamp(accessor.GetValueInt32(nameof(ChartForecastDays), 2), 1, OpenMeteoClient.MaxForecastDays);
            set {
                accessor.SetValueInt32(nameof(ChartForecastDays), Math.Clamp(value, 1, OpenMeteoClient.MaxForecastDays));
                RaisePropertyChanged();
            }
        }

        public int MinimumClearHours {
            get => accessor.GetValueInt32(nameof(MinimumClearHours), 2);
            set => SetInt32(value);
        }

        // Empty or "auto" selects the model from the site coordinates; see ForecastModels.Resolve.
        public string ForecastModelId {
            get => accessor.GetValueString(nameof(ForecastModelId), Forecast.ForecastModel.AutoId);
            set {
                accessor.SetValueString(nameof(ForecastModelId), value);
                RaisePropertyChanged();
            }
        }

        public CloudCoverMetric CloudMetric {
            get => accessor.GetValueEnum(nameof(CloudMetric), CloudCoverMetric.LowMidHalfHigh);
            set {
                accessor.SetValueEnum(nameof(CloudMetric), value);
                RaisePropertyChanged();
            }
        }

        public TwilightDefinition Twilight {
            get => accessor.GetValueEnum(nameof(Twilight), TwilightDefinition.Astronomical);
            set {
                accessor.SetValueEnum(nameof(Twilight), value);
                RaisePropertyChanged();
            }
        }

        public bool UseManualLocation {
            get => accessor.GetValueBoolean(nameof(UseManualLocation), false);
            set {
                accessor.SetValueBoolean(nameof(UseManualLocation), value);
                RaisePropertyChanged();
                RaisePropertyChanged(nameof(Site));
            }
        }

        public double ManualLatitude {
            get => accessor.GetValueDouble(nameof(ManualLatitude), 0d);
            set => SetDouble(value, nameof(Site));
        }

        public double ManualLongitude {
            get => accessor.GetValueDouble(nameof(ManualLongitude), 0d);
            set => SetDouble(value, nameof(Site));
        }

        public double ManualElevation {
            get => accessor.GetValueDouble(nameof(ManualElevation), 0d);
            set => SetDouble(value, nameof(Site));
        }

        public LiveSkySource LiveSource {
            get => accessor.GetValueEnum(nameof(LiveSource), LiveSkySource.SkyTemperature);
            set {
                accessor.SetValueEnum(nameof(LiveSource), value);
                RaisePropertyChanged();
            }
        }

        public bool AutoConnectWeatherDevice {
            get => accessor.GetValueBoolean(nameof(AutoConnectWeatherDevice), false);
            set {
                accessor.SetValueBoolean(nameof(AutoConnectWeatherDevice), value);
                RaisePropertyChanged();
            }
        }

        public double ManualSkyClearAt {
            get => accessor.GetValueDouble(nameof(ManualSkyClearAt), -5d);
            set => SetDouble(value);
        }

        public double ManualSkyOvercastAt {
            get => accessor.GetValueDouble(nameof(ManualSkyOvercastAt), 0d);
            set => SetDouble(value);
        }

        // See SkyStateBlender R3. Default off: the sensor measures the sky, the model forecasts a grid cell.
        public bool ForecastOverridesClear {
            get => accessor.GetValueBoolean(nameof(ForecastOverridesClear), false);
            set {
                accessor.SetValueBoolean(nameof(ForecastOverridesClear), value);
                RaisePropertyChanged();
            }
        }

        // Notifications go out to the Discord webhook below, stored encrypted for the current Windows user.
        public bool NotificationsEnabled {
            get => accessor.GetValueBoolean(nameof(NotificationsEnabled), false);
            set {
                accessor.SetValueBoolean(nameof(NotificationsEnabled), value);
                RaisePropertyChanged();
            }
        }

        // How often a waiting instruction repeats the conditions report.
        public int NotifyIntervalSeconds {
            get => accessor.GetValueInt32(nameof(NotifyIntervalSeconds), 900);
            set => SetInt32(value);
        }

        public bool NotifyDiscord {
            get => accessor.GetValueBoolean(nameof(NotifyDiscord), true);
            set {
                accessor.SetValueBoolean(nameof(NotifyDiscord), value);
                RaisePropertyChanged();
            }
        }

        public string DiscordWebhookUrl {
            get => Secret.Unprotect(accessor.GetValueString(nameof(DiscordWebhookUrl), string.Empty));
            set {
                accessor.SetValueString(nameof(DiscordWebhookUrl), Secret.Protect(value?.Trim()));
                RaisePropertyChanged();
            }
        }

        public bool InfluxEnabled {
            get => accessor.GetValueBoolean(nameof(InfluxEnabled), false);
            set {
                accessor.SetValueBoolean(nameof(InfluxEnabled), value);
                RaisePropertyChanged();
            }
        }

        public string InfluxUrl {
            get => accessor.GetValueString(nameof(InfluxUrl), string.Empty);
            set {
                accessor.SetValueString(nameof(InfluxUrl), value?.Trim() ?? string.Empty);
                RaisePropertyChanged();
            }
        }

        public string InfluxOrg {
            get => accessor.GetValueString(nameof(InfluxOrg), string.Empty);
            set {
                accessor.SetValueString(nameof(InfluxOrg), value?.Trim() ?? string.Empty);
                RaisePropertyChanged();
            }
        }

        public string InfluxBucket {
            get => accessor.GetValueString(nameof(InfluxBucket), string.Empty);
            set {
                accessor.SetValueString(nameof(InfluxBucket), value?.Trim() ?? string.Empty);
                RaisePropertyChanged();
            }
        }

        public string InfluxToken {
            get => Secret.Unprotect(accessor.GetValueString(nameof(InfluxToken), string.Empty));
            set {
                accessor.SetValueString(nameof(InfluxToken), Secret.Protect(value?.Trim()));
                RaisePropertyChanged();
            }
        }

        public int InfluxLiveIntervalSeconds {
            get => accessor.GetValueInt32(nameof(InfluxLiveIntervalSeconds), 60);
            set => SetInt32(value);
        }

        public string InfluxEventsMeasurement {
            get => accessor.GetValueString(nameof(InfluxEventsMeasurement), Influx.InfluxPoints.DefaultEventsMeasurement);
            set {
                accessor.SetValueString(nameof(InfluxEventsMeasurement),
                    string.IsNullOrWhiteSpace(value) ? Influx.InfluxPoints.DefaultEventsMeasurement : value.Trim());
                RaisePropertyChanged();
            }
        }

        public bool UseSkyCalibration {
            get => accessor.GetValueBoolean(nameof(UseSkyCalibration), true);
            set {
                accessor.SetValueBoolean(nameof(UseSkyCalibration), value);
                RaisePropertyChanged();
            }
        }

        public double BorderlineMarginPercent {
            get => accessor.GetValueDouble(nameof(BorderlineMarginPercent), 10d);
            set => SetDouble(value);
        }

        public int RequiredAgreement {
            get => accessor.GetValueInt32(nameof(RequiredAgreement), 3);
            set => SetInt32(value);
        }

        private void SetDouble(double value, string alsoRaise = null, [CallerMemberName] string name = null) {
            accessor.SetValueDouble(name, value);
            RaisePropertyChanged(name);
            if (alsoRaise != null) {
                RaisePropertyChanged(alsoRaise);
            }
        }

        private void SetInt32(int value, [CallerMemberName] string name = null) {
            accessor.SetValueInt32(name, value);
            RaisePropertyChanged(name);
        }
    }
}
